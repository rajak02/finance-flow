using System.Text.Json;
using Microsoft.Extensions.AI;
using OllamaSharp;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<IChatClient>(_ =>
    new OllamaApiClient(new Uri("http://localhost:11434"), "llama3.2"));
var app = builder.Build();

// ---------- JSON file store (simple, portable, easy to back up) ----------
var dataDir = Path.Combine(app.Environment.ContentRootPath, "data");
Directory.CreateDirectory(dataDir);
var jsonOpts = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
var gate = new SemaphoreSlim(1, 1);

async Task<List<T>> Load<T>(string file)
{
    var path = Path.Combine(dataDir, file);
    if (!File.Exists(path)) return new List<T>();
    var text = await File.ReadAllTextAsync(path);
    return string.IsNullOrWhiteSpace(text) ? new List<T>() : JsonSerializer.Deserialize<List<T>>(text, jsonOpts) ?? new List<T>();
}
async Task Save<T>(string file, List<T> items) =>
    await File.WriteAllTextAsync(Path.Combine(dataDir, file), JsonSerializer.Serialize(items, jsonOpts));

// Seed two starter accounts on first run
await gate.WaitAsync();
try
{
    var seed = await Load<Account>("accounts.json");
    if (seed.Count == 0)
    {
        seed.Add(new Account(Guid.NewGuid().ToString(), "Main Bank", "Bank", 0, "#7c5cff"));
        seed.Add(new Account(Guid.NewGuid().ToString(), "Cash Wallet", "Cash", 0, "#00c2a8"));
        await Save("accounts.json", seed);
    }
}
finally { gate.Release(); }

// ---------- Accounts CRUD ----------
app.MapGet("/api/accounts", async () => Results.Ok(await Load<Account>("accounts.json")));

app.MapPost("/api/accounts", async (AccountInput input) =>
{
    await gate.WaitAsync();
    try
    {
        var list = await Load<Account>("accounts.json");
        var acc = new Account(Guid.NewGuid().ToString(), input.Name, input.Type, input.OpeningBalance, input.Color ?? "#7c5cff");
        list.Add(acc); await Save("accounts.json", list);
        return Results.Ok(acc);
    }
    finally { gate.Release(); }
});

app.MapPut("/api/accounts/{id}", async (string id, AccountInput input) =>
{
    await gate.WaitAsync();
    try
    {
        var list = await Load<Account>("accounts.json");
        var i = list.FindIndex(a => a.Id == id);
        if (i < 0) return Results.NotFound();
        list[i] = list[i] with { Name = input.Name, Type = input.Type, OpeningBalance = input.OpeningBalance, Color = input.Color ?? list[i].Color };
        await Save("accounts.json", list);
        return Results.Ok(list[i]);
    }
    finally { gate.Release(); }
});

app.MapDelete("/api/accounts/{id}", async (string id) =>
{
    await gate.WaitAsync();
    try
    {
        var list = await Load<Account>("accounts.json");
        list.RemoveAll(a => a.Id == id);
        await Save("accounts.json", list);
        return Results.NoContent();
    }
    finally { gate.Release(); }
});

// ---------- Transactions ----------
app.MapGet("/api/transactions", async (string? from, string? to, string? accountId) =>
{
    var list = await Load<Txn>("transactions.json");
    IEnumerable<Txn> q = list;
    if (DateOnly.TryParse(from, out var f)) q = q.Where(t => t.Date >= f);
    if (DateOnly.TryParse(to, out var t2)) q = q.Where(t => t.Date <= t2);
    if (!string.IsNullOrEmpty(accountId)) q = q.Where(t => t.AccountId == accountId || t.ToAccountId == accountId);
    return Results.Ok(q.OrderByDescending(t => t.Date).ToList());
});

app.MapPost("/api/transactions", async (TxnInput input) =>
{
    await gate.WaitAsync();
    try
    {
        var list = await Load<Txn>("transactions.json");
        var txn = new Txn(Guid.NewGuid().ToString(), input.Date, input.Amount, input.Kind, input.AccountId, input.ToAccountId, input.Category, input.Description);
        list.Add(txn); await Save("transactions.json", list);
        return Results.Ok(txn);
    }
    finally { gate.Release(); }
});

app.MapPut("/api/transactions/{id}", async (string id, TxnInput input) =>
{
    await gate.WaitAsync();
    try
    {
        var list = await Load<Txn>("transactions.json");
        var i = list.FindIndex(t => t.Id == id);
        if (i < 0) return Results.NotFound();
        list[i] = new Txn(id, input.Date, input.Amount, input.Kind, input.AccountId, input.ToAccountId, input.Category, input.Description);
        await Save("transactions.json", list);
        return Results.Ok(list[i]);
    }
    finally { gate.Release(); }
});

app.MapDelete("/api/transactions/{id}", async (string id) =>
{
    await gate.WaitAsync();
    try
    {
        var list = await Load<Txn>("transactions.json");
        list.RemoveAll(t => t.Id == id);
        await Save("transactions.json", list);
        return Results.NoContent();
    }
    finally { gate.Release(); }
});

// ---------- Summary: balances computed from opening + transactions ----------
app.MapGet("/api/summary", async () =>
{
    var accounts = await Load<Account>("accounts.json");
    var txns = await Load<Txn>("transactions.json");
    var balances = accounts.Select(a =>
    {
        decimal bal = a.OpeningBalance;
        foreach (var t in txns)
        {
            if (t.Kind == "income" && t.AccountId == a.Id) bal += t.Amount;
            if (t.Kind == "expense" && t.AccountId == a.Id) bal -= t.Amount;
            if (t.Kind == "transfer" && t.AccountId == a.Id) bal -= t.Amount;
            if (t.Kind == "transfer" && t.ToAccountId == a.Id) bal += t.Amount;
        }
        return new { a.Id, a.Name, a.Type, a.Color, Balance = bal };
    }).ToList();
    return Results.Ok(new
    {
        totalBalance = balances.Sum(b => b.Balance),
        totalIncome = txns.Where(t => t.Kind == "income").Sum(t => t.Amount),
        totalExpense = txns.Where(t => t.Kind == "expense").Sum(t => t.Amount),
        accounts = balances
    });
});

// ---------- Agent chat: history stored in JSON, replies streamed from Ollama ----------
app.MapGet("/api/chats", async () =>
{
    var chats = await Load<ChatThread>("chats.json");
    return Results.Ok(chats.OrderByDescending(c => c.UpdatedAt)
        .Select(c => new { c.Id, c.Title, c.UpdatedAt, count = c.Messages.Count }));
});

app.MapGet("/api/chats/{id}", async (string id) =>
{
    var chats = await Load<ChatThread>("chats.json");
    var chat = chats.FirstOrDefault(c => c.Id == id);
    return chat is null ? Results.NotFound() : Results.Ok(chat);
});

app.MapDelete("/api/chats/{id}", async (string id) =>
{
    await gate.WaitAsync();
    try
    {
        var chats = await Load<ChatThread>("chats.json");
        chats.RemoveAll(c => c.Id == id);
        await Save("chats.json", chats);
        return Results.NoContent();
    }
    finally { gate.Release(); }
});

app.MapPost("/api/agent/chat", async (AgentRequest req, IChatClient chat, HttpResponse response) =>
{
    // Build a finance snapshot with PRE-COMPUTED numbers.
    // Rule: C# does all maths; the LLM only reads and explains.
    var accounts = await Load<Account>("accounts.json");
    var txns = await Load<Txn>("transactions.json");
    string AccName(string? id) => accounts.FirstOrDefault(a => a.Id == id)?.Name ?? "unknown";
    decimal Balance(Account a)
    {
        decimal bal = a.OpeningBalance;
        foreach (var t in txns)
        {
            if (t.Kind == "income" && t.AccountId == a.Id) bal += t.Amount;
            if (t.Kind == "expense" && t.AccountId == a.Id) bal -= t.Amount;
            if (t.Kind == "transfer" && t.AccountId == a.Id) bal -= t.Amount;
            if (t.Kind == "transfer" && t.ToAccountId == a.Id) bal += t.Amount;
        }
        return bal;
    }
    var today = DateOnly.FromDateTime(DateTime.Now);
    var thisMonth = txns.Where(t => t.Date.Year == today.Year && t.Date.Month == today.Month).ToList();
    var lastMonthDate = today.AddMonths(-1);
    var lastMonth = txns.Where(t => t.Date.Year == lastMonthDate.Year && t.Date.Month == lastMonthDate.Month).ToList();
    string CatTotals(List<Txn> list) => string.Join(", ", list.Where(t => t.Kind == "expense")
        .GroupBy(t => t.Category).OrderByDescending(g => g.Sum(t => t.Amount))
        .Select(g => $"{g.Key}: {g.Sum(t => t.Amount):0.00}"));
    var recent = txns.OrderByDescending(t => t.Date).Take(30)
        .Select(t => $"{t.Date:yyyy-MM-dd} {t.Kind} {t.Amount:0.00} [{t.Category}] {t.Description} ({AccName(t.AccountId)}{(t.Kind == "transfer" ? " -> " + AccName(t.ToAccountId) : "")})");
    var snapshot =
        $"Today: {today:yyyy-MM-dd}\n" +
        $"Account balances (exact, already calculated):\n" +
        string.Join("\n", accounts.Select(a => $"- {a.Name} ({a.Type}): {Balance(a):0.00}")) + "\n" +
        $"TOTAL BALANCE (exact): {accounts.Sum(Balance):0.00}\n" +
        $"All-time total income: {txns.Where(t => t.Kind == "income").Sum(t => t.Amount):0.00}\n" +
        $"All-time total expense: {txns.Where(t => t.Kind == "expense").Sum(t => t.Amount):0.00}\n" +
        $"This month ({today:yyyy-MM}) income: {thisMonth.Where(t => t.Kind == "income").Sum(t => t.Amount):0.00}, expense: {thisMonth.Where(t => t.Kind == "expense").Sum(t => t.Amount):0.00}\n" +
        $"This month expense by category: {CatTotals(thisMonth)}\n" +
        $"Last month ({lastMonthDate:yyyy-MM}) income: {lastMonth.Where(t => t.Kind == "income").Sum(t => t.Amount):0.00}, expense: {lastMonth.Where(t => t.Kind == "expense").Sum(t => t.Amount):0.00}\n" +
        $"Last month expense by category: {CatTotals(lastMonth)}\n" +
        $"Today ({today:yyyy-MM-dd}) income: {txns.Where(t => t.Date == today && t.Kind == "income").Sum(t => t.Amount):0.00}, expense: {txns.Where(t => t.Date == today && t.Kind == "expense").Sum(t => t.Amount):0.00}\n" +
        $"Last 7 days expense: {txns.Where(t => t.Date > today.AddDays(-7) && t.Kind == "expense").Sum(t => t.Amount):0.00}\n" +
        $"Last 30 days income: {txns.Where(t => t.Date > today.AddDays(-30) && t.Kind == "income").Sum(t => t.Amount):0.00}, expense: {txns.Where(t => t.Date > today.AddDays(-30) && t.Kind == "expense").Sum(t => t.Amount):0.00}\n" +
        $"All-time expense by category: {CatTotals(txns)}\n" +
        $"Biggest single expense: {(txns.Where(t => t.Kind == "expense").OrderByDescending(t => t.Amount).FirstOrDefault() is { } big ? $"{big.Amount:0.00} on {big.Date:yyyy-MM-dd} [{big.Category}] {big.Description}" : "none")}\n" +
        $"Transaction count: {txns.Count}\n" +
        $"Recent transactions (newest first):\n{string.Join("\n", recent)}";

    await gate.WaitAsync();
    ChatThread thread;
    try
    {
        var chats = await Load<ChatThread>("chats.json");
        thread = chats.FirstOrDefault(c => c.Id == req.ChatId)
            ?? new ChatThread(req.ChatId ?? Guid.NewGuid().ToString(),
                req.Message.Length > 40 ? req.Message[..40] : req.Message,
                DateTime.UtcNow, new List<ChatMsg>());
        if (!chats.Any(c => c.Id == thread.Id)) chats.Add(thread);
        thread.Messages.Add(new ChatMsg("user", req.Message));
        thread.UpdatedAt = DateTime.UtcNow;
        await Save("chats.json", chats);
    }
    finally { gate.Release(); }

    // Deterministic answers: common money questions are answered by C# directly,
    // so the small model can never flip-flop or agree with a wrong number.
    var direct = TryDirectAnswer(req.Message, accounts, txns, Balance);
    if (direct is not null)
    {
        response.ContentType = "text/plain; charset=utf-8";
        foreach (var word in direct.Split(' '))
        {
            await response.WriteAsync(word + " ");
            await response.Body.FlushAsync();
            await Task.Delay(15);
        }
        await gate.WaitAsync();
        try
        {
            var chats = await Load<ChatThread>("chats.json");
            var saved = chats.FirstOrDefault(c => c.Id == thread.Id);
            if (saved is not null)
            {
                saved.Messages.Add(new ChatMsg("assistant", direct));
                saved.UpdatedAt = DateTime.UtcNow;
                await Save("chats.json", chats);
            }
        }
        finally { gate.Release(); }
        return;
    }

    var history = new List<ChatMessage>
    {
        new(ChatRole.System,
            "You are FinanceFlow Agent, a friendly personal finance assistant. " +
            "STRICT RULES: (1) Use ONLY numbers written in the snapshot below. " +
            "(2) NEVER calculate, add, subtract or estimate any number yourself - every total you need is already calculated. " +
            "(3) Copy amounts exactly as written. (4) If the snapshot does not contain the answer, say: I do not have that data yet. " +
            "(5) Never agree with a number the user suggests unless it exactly matches the snapshot; politely correct them with the snapshot number. Always state the time period with every amount. (6) Keep answers short, simple words.\n\nFINANCE SNAPSHOT:\n" + snapshot)
    };
    foreach (var m in thread.Messages)
        history.Add(new ChatMessage(m.Role == "user" ? ChatRole.User : ChatRole.Assistant, m.Text));

    response.ContentType = "text/plain; charset=utf-8";
    var reply = "";
    await foreach (var update in chat.GetStreamingResponseAsync(history, new ChatOptions { Temperature = 0f }))
    {
        reply += update.Text;
        await response.WriteAsync(update.Text);
        await response.Body.FlushAsync();
    }

    await gate.WaitAsync();
    try
    {
        var chats = await Load<ChatThread>("chats.json");
        var saved = chats.FirstOrDefault(c => c.Id == thread.Id);
        if (saved is not null)
        {
            saved.Messages.Add(new ChatMsg("assistant", reply));
            saved.UpdatedAt = DateTime.UtcNow;
            await Save("chats.json", chats);
        }
    }
    finally { gate.Release(); }
});

app.Run();

static string? TryDirectAnswer(string q, List<Account> accounts, List<Txn> txns, Func<Account, decimal> balance)
{
    var s = q.ToLowerInvariant();
    var today = DateOnly.FromDateTime(DateTime.Now);
    bool Has(params string[] words) => words.Any(w => s.Contains(w));
    decimal Sum(Func<Txn, bool> f) => txns.Where(f).Sum(t => t.Amount);
    string M(decimal v) => $"${v:0.00}";

    var categories = txns.Select(t => t.Category).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    var cat = categories.FirstOrDefault(c => s.Contains(c.ToLowerInvariant()));
    if (cat is not null)
    {
        var lm = today.AddMonths(-1);
        var thisMonth = Sum(t => t.Kind == "expense" && t.Category.Equals(cat, StringComparison.OrdinalIgnoreCase) && t.Date.Year == today.Year && t.Date.Month == today.Month);
        var lastMonth = Sum(t => t.Kind == "expense" && t.Category.Equals(cat, StringComparison.OrdinalIgnoreCase) && t.Date.Year == lm.Year && t.Date.Month == lm.Month);
        var allTime = Sum(t => t.Kind == "expense" && t.Category.Equals(cat, StringComparison.OrdinalIgnoreCase));
        var count = txns.Count(t => t.Kind == "expense" && t.Category.Equals(cat, StringComparison.OrdinalIgnoreCase));
        return $"{cat} expense - this month: {M(thisMonth)}. Last month: {M(lastMonth)}. All time: {M(allTime)} across {count} transactions. These numbers come straight from your transactions, so they will not change unless you add or edit one.";
    }
    if (Has("total balance", "my balance", "how much money", "net worth"))
    {
        var parts = accounts.Select(a => $"{a.Name}: {M(balance(a))}");
        return $"Your total balance is {M(accounts.Sum(balance))}. " + string.Join(". ", parts) + ".";
    }
    if (Has("spend", "spent", "expense") && Has("this month"))
    {
        var total = Sum(t => t.Kind == "expense" && t.Date.Year == today.Year && t.Date.Month == today.Month);
        var cats = txns.Where(t => t.Kind == "expense" && t.Date.Year == today.Year && t.Date.Month == today.Month)
            .GroupBy(t => t.Category).OrderByDescending(g => g.Sum(t => t.Amount))
            .Select(g => $"{g.Key}: {M(g.Sum(t => t.Amount))}").ToList();
        return $"This month you spent {M(total)}. By category - " + (cats.Any() ? string.Join(", ", cats) : "no expenses yet") + ".";
    }
    if (Has("spend", "spent", "expense") && Has("last month"))
    {
        var lm = today.AddMonths(-1);
        return $"Last month you spent {M(Sum(t => t.Kind == "expense" && t.Date.Year == lm.Year && t.Date.Month == lm.Month))}.";
    }
    if (Has("income", "earned") && Has("this month"))
        return $"This month your income is {M(Sum(t => t.Kind == "income" && t.Date.Year == today.Year && t.Date.Month == today.Month))}.";
    if (Has("today") && Has("spend", "spent", "expense"))
        return $"Today you spent {M(Sum(t => t.Kind == "expense" && t.Date == today))}.";
    if (Has("biggest", "largest", "highest"))
    {
        var big = txns.Where(t => t.Kind == "expense").OrderByDescending(t => t.Amount).FirstOrDefault();
        return big is null ? "You have no expenses yet." : $"Your biggest expense is {M(big.Amount)} on {big.Date:yyyy-MM-dd} [{big.Category}] {big.Description}.";
    }
    return null;
}


record Account(string Id, string Name, string Type, decimal OpeningBalance, string Color);
record AccountInput(string Name, string Type, decimal OpeningBalance, string? Color);
record Txn(string Id, DateOnly Date, decimal Amount, string Kind, string AccountId, string? ToAccountId, string Category, string Description);
record TxnInput(DateOnly Date, decimal Amount, string Kind, string AccountId, string? ToAccountId, string Category, string Description);
record ChatMsg(string Role, string Text);
record AgentRequest(string Message, string? ChatId);
class ChatThread
{
    public ChatThread() { }
    public ChatThread(string id, string title, DateTime updatedAt, List<ChatMsg> messages)
    { Id = id; Title = title; UpdatedAt = updatedAt; Messages = messages; }
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
    public List<ChatMsg> Messages { get; set; } = new();
}
