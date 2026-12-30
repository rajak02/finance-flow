import { useEffect, useMemo, useRef, useState } from 'react';

const money = n => '$' + Number(n || 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const iso = d => d.toISOString().slice(0, 10);
const monthAgo = () => { const d = new Date(); d.setMonth(d.getMonth() - 1); return iso(d); };

async function api(path, opts) {
  const r = await fetch(path, { headers: { 'Content-Type': 'application/json' }, ...opts });
  if (!r.ok) throw new Error(path + ' ' + r.status);
  return r.status === 204 ? null : r.json();
}

export default function App() {
  const [accounts, setAccounts] = useState([]);
  const [txns, setTxns] = useState([]);
  const [summary, setSummary] = useState(null);
  const [from, setFrom] = useState(monthAgo());
  const [to, setTo] = useState(iso(new Date()));
  const [error, setError] = useState('');
  const [txnForm, setTxnForm] = useState({ date: iso(new Date()), amount: '', kind: 'expense', accountId: '', toAccountId: '', category: 'Food', description: '' });
  const [editTxn, setEditTxn] = useState(null);
  const [accForm, setAccForm] = useState({ name: '', type: 'Bank', openingBalance: 0, color: '#7c5cff' });
  const [editAcc, setEditAcc] = useState(null);
  const [chats, setChats] = useState([]);
  const [chatId, setChatId] = useState(null);
  const [messages, setMessages] = useState([]);
  const [chatInput, setChatInput] = useState('');
  const [busy, setBusy] = useState(false);
  const [chatOpen, setChatOpen] = useState(false);
  const THEMES = [
    { id: 'midnight', name: 'Midnight', swatch: 'linear-gradient(135deg,#7c5cff,#00e0b8)' },
    { id: 'ocean', name: 'Ocean', swatch: 'linear-gradient(135deg,#0077ff,#00d4ff)' },
    { id: 'sunset', name: 'Sunset', swatch: 'linear-gradient(135deg,#ff5c8a,#ffb347)' },
    { id: 'forest', name: 'Forest', swatch: 'linear-gradient(135deg,#00b894,#a3e635)' },
    { id: 'light', name: 'Light', swatch: 'linear-gradient(135deg,#ffffff,#c7d2fe)' },
  ];
  // Load saved theme preference (falls back to Midnight)
  const [theme, setTheme] = useState(() => localStorage.getItem('kaasu-theme') || 'midnight');
  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    localStorage.setItem('kaasu-theme', theme); // save preference for next visit
  }, [theme]);
  const chatInputRef = useRef(null);
  const messagesEndRef = useRef(null);
  const messagesBoxRef = useRef(null);
  const heroRef = useRef(null);

  async function loadAll() {
    try {
      const [a, s, c] = await Promise.all([api('/api/accounts'), api('/api/summary'), api('/api/chats')]);
      setAccounts(a); setSummary(s); setChats(c); setError('');
      setTxnForm(f => ({ ...f, accountId: f.accountId || a[0]?.id || '' }));
    } catch { setError('Could not reach Finance.Api on port 5120. Is dotnet run running in the backend folder?'); }
  }
  async function loadTxns() {
    try { setTxns(await api(`/api/transactions?from=${from}&to=${to}`)); } catch {}
  }
  useEffect(() => { loadAll(); }, []);
  useEffect(() => { loadTxns(); }, [from, to]);
  useEffect(() => { if (!busy) chatInputRef.current?.focus(); }, [busy]);
  // Always keep the latest message visible: on open, on send, and while streaming
  useEffect(() => {
    const box = messagesBoxRef.current;
    if (box) box.scrollTop = box.scrollHeight;
    messagesEndRef.current?.scrollIntoView({ behavior: 'smooth', block: 'end' });
  }, [messages, chatOpen]);

  // Scroll-reveal animation
  useEffect(() => {
    const io = new IntersectionObserver(es => es.forEach(e => e.isIntersecting && e.target.classList.add('show')), { threshold: 0.12 });
    document.querySelectorAll('.reveal').forEach(el => io.observe(el));
    return () => io.disconnect();
  }, [txns, accounts]);

  const accName = id => accounts.find(a => a.id === id)?.name || '—';
  const periodIncome = useMemo(() => txns.filter(t => t.kind === 'income').reduce((s, t) => s + t.amount, 0), [txns]);
  const periodExpense = useMemo(() => txns.filter(t => t.kind === 'expense').reduce((s, t) => s + t.amount, 0), [txns]);
  const byCategory = useMemo(() => {
    const m = {};
    txns.filter(t => t.kind === 'expense').forEach(t => m[t.category] = (m[t.category] || 0) + t.amount);
    return Object.entries(m).sort((a, b) => b[1] - a[1]).slice(0, 6);
  }, [txns]);
  const maxCat = Math.max(1, ...byCategory.map(([, v]) => v));

  async function saveTxn(e) {
    e.preventDefault();
    const body = { ...txnForm, amount: Number(txnForm.amount), toAccountId: txnForm.kind === 'transfer' ? txnForm.toAccountId : null };
    if (editTxn) await api('/api/transactions/' + editTxn, { method: 'PUT', body: JSON.stringify(body) });
    else await api('/api/transactions', { method: 'POST', body: JSON.stringify(body) });
    setEditTxn(null);
    setTxnForm(f => ({ ...f, amount: '', description: '' }));
    loadTxns(); loadAll();
  }
  async function saveAcc(e) {
    e.preventDefault();
    const body = { ...accForm, openingBalance: Number(accForm.openingBalance) };
    if (editAcc) await api('/api/accounts/' + editAcc, { method: 'PUT', body: JSON.stringify(body) });
    else await api('/api/accounts', { method: 'POST', body: JSON.stringify(body) });
    setEditAcc(null); setAccForm({ name: '', type: 'Bank', openingBalance: 0, color: '#7c5cff' });
    loadAll();
  }

  async function openChat(id) {
    const c = await api('/api/chats/' + id);
    setChatId(id); setMessages(c.messages); setChatOpen(true);
  }
  function newChat() { setChatId(crypto.randomUUID()); setMessages([]); setChatOpen(true); setTimeout(() => chatInputRef.current?.focus(), 50); }

  async function sendChat() {
    const text = chatInput.trim();
    if (!text || busy) return;
    const id = chatId || crypto.randomUUID();
    setChatId(id); setChatInput(''); setBusy(true);
    setMessages(m => [...m, { role: 'user', text }, { role: 'assistant', text: '' }]);
    try {
      const res = await fetch('/api/agent/chat', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ message: text, chatId: id })
      });
      if (!res.ok || !res.body) throw new Error('agent ' + res.status);
      const reader = res.body.getReader(); const dec = new TextDecoder();
      while (true) {
        const { value, done } = await reader.read(); if (done) break;
        const chunk = dec.decode(value, { stream: true });
        setMessages(m => { const c = [...m]; c[c.length - 1] = { role: 'assistant', text: c[c.length - 1].text + chunk }; return c; });
      }
    } catch {
      setMessages(m => { const c = [...m]; c[c.length - 1] = { role: 'assistant', text: 'Agent could not reach the API/Ollama. Check dotnet run (5120) and Ollama are running.' }; return c; });
    } finally { setBusy(false); loadAll(); }
  }

  function tilt(e) {
    const el = heroRef.current; if (!el) return;
    const r = el.getBoundingClientRect();
    const x = (e.clientX - r.left) / r.width - 0.5, y = (e.clientY - r.top) / r.height - 0.5;
    el.style.transform = `perspective(900px) rotateY(${x * 10}deg) rotateX(${-y * 10}deg)`;
  }

  return (
    <div className="wrap">
      <div className="orb o1" /><div className="orb o2" /><div className="orb o3" />
      <header className="top">
        <div className="logo">🪙Me & My$<span></span></div>
        <div className="themePicker" title="Choose theme">
          {THEMES.map(t => (
            <button key={t.id} title={t.name} aria-label={t.name + ' theme'}
              className={'swatch' + (theme === t.id ? ' active' : '')}
              style={{ background: t.swatch }} onClick={() => setTheme(t.id)} />
          ))}
        </div>
      </header>

      <section className="hero reveal" ref={heroRef} onMouseMove={tilt} onMouseLeave={() => heroRef.current.style.transform = ''}>
        <div className="kinetic"><span>TRACK.</span><span className="outline">PLAN.</span><span>GROW.</span></div>
        <div className="heroBalance">
          <small>Total balance</small>
          <strong>{money(summary?.totalBalance)}</strong>
          <div className="heroStats">
            <span className="up">▲ Income {money(summary?.totalIncome)}</span>
            <span className="down">▼ Expense {money(summary?.totalExpense)}</span>
          </div>
        </div>
        <div className="coin c1">$</div><div className="coin c2">₹</div><div className="coin c3">%</div>
      </section>

      {error && <div className="error reveal">{error}</div>}

      <main className="bento">
        <section className="card glass span2 reveal">
          <h2>Accounts</h2>
          <div className="accGrid">
            {(summary?.accounts || []).map(a => (
              <div className="acc" key={a.id} style={{ '--c': a.color }}>
                <div className="accTop"><span className="dot" />{a.name}<em>{a.type}</em></div>
                <strong>{money(a.balance)}</strong>
                <div className="rowBtns">
                  <button onClick={() => { const full = accounts.find(x => x.id === a.id); setEditAcc(a.id); setAccForm({ name: full.name, type: full.type, openingBalance: full.openingBalance, color: full.color }); }}>Edit</button>
                  <button className="danger" onClick={async () => { if (confirm('Delete account ' + a.name + '?')) { await api('/api/accounts/' + a.id, { method: 'DELETE' }); loadAll(); } }}>Delete</button>
                </div>
              </div>
            ))}
          </div>
          <form className="inlineForm" onSubmit={saveAcc}>
            <input placeholder="Account name" required value={accForm.name} onChange={e => setAccForm({ ...accForm, name: e.target.value })} />
            <select value={accForm.type} onChange={e => setAccForm({ ...accForm, type: e.target.value })}>
              <option>Bank</option><option>Cash</option><option>Credit Card</option><option>Savings</option><option>Investment</option>
            </select>
            <input type="number" step="0.01" placeholder="Opening" value={accForm.openingBalance} onChange={e => setAccForm({ ...accForm, openingBalance: e.target.value })} />
            <input type="color" value={accForm.color} onChange={e => setAccForm({ ...accForm, color: e.target.value })} />
            <button className="primary">{editAcc ? 'Save account' : '+ Add account'}</button>
            {editAcc && <button type="button" onClick={() => setEditAcc(null)}>Cancel</button>}
          </form>
        </section>

        <section className="card glass reveal">
          <h2>This period</h2>
          <div className="bigNum up">{money(periodIncome)}</div><small>income</small>
          <div className="bigNum down">{money(periodExpense)}</div><small>expense</small>
          <div className="net">Net <strong className={periodIncome - periodExpense >= 0 ? 'up' : 'down'}>{money(periodIncome - periodExpense)}</strong></div>
        </section>

        <section className="card glass reveal">
          <h2>Spending by category</h2>
          {byCategory.length === 0 && <p className="muted">No expenses in this period yet.</p>}
          {byCategory.map(([cat, v]) => (
            <div className="barRow" key={cat}><span>{cat}</span>
              <div className="bar"><i style={{ width: (v / maxCat * 100) + '%' }} /></div><b>{money(v)}</b></div>
          ))}
        </section>

        <section className="card glass span2 reveal">
          <h2>{editTxn ? 'Edit transaction' : 'Add transaction'}</h2>
          <form className="txnForm" onSubmit={saveTxn}>
            <label>Date<input type="date" required value={txnForm.date} onChange={e => setTxnForm({ ...txnForm, date: e.target.value })} /></label>
            <label>Amount<input type="number" step="0.01" min="0" required placeholder="0.00" value={txnForm.amount} onChange={e => setTxnForm({ ...txnForm, amount: e.target.value })} /></label>
            <label>Type<select value={txnForm.kind} onChange={e => setTxnForm({ ...txnForm, kind: e.target.value })}>
              <option value="expense">Expense</option><option value="income">Income</option><option value="transfer">Transfer</option></select></label>
            <label>{txnForm.kind === 'transfer' ? 'From account' : 'Account'}
              <select required value={txnForm.accountId} onChange={e => setTxnForm({ ...txnForm, accountId: e.target.value })}>
                {accounts.map(a => <option key={a.id} value={a.id}>{a.name}</option>)}
              </select></label>
            {txnForm.kind === 'transfer' && (
              <label>To account<select required value={txnForm.toAccountId} onChange={e => setTxnForm({ ...txnForm, toAccountId: e.target.value })}>
                <option value="">Select…</option>
                {accounts.filter(a => a.id !== txnForm.accountId).map(a => <option key={a.id} value={a.id}>{a.name}</option>)}
              </select></label>)}
            <label>Category<select value={txnForm.category} onChange={e => setTxnForm({ ...txnForm, category: e.target.value })}>
              {['Food','Groceries','Rent','Bills','Travel','Shopping','Health','Salary','Business','Entertainment','Other'].map(c => <option key={c}>{c}</option>)}
            </select></label>
            <label className="grow">Description<input placeholder="What was this for?" value={txnForm.description} onChange={e => setTxnForm({ ...txnForm, description: e.target.value })} /></label>
            <button className="primary big">{editTxn ? 'Save changes' : '+ Add transaction'}</button>
            {editTxn && <button type="button" onClick={() => setEditTxn(null)}>Cancel</button>}
          </form>
        </section>

        <section className="card glass span2 reveal">
          <div className="cardHead"><h2>Transactions</h2>
            <div className="filters">
              <label>From<input type="date" value={from} onChange={e => setFrom(e.target.value)} /></label>
              <label>To<input type="date" value={to} onChange={e => setTo(e.target.value)} /></label>
              <button onClick={() => { setFrom(monthAgo()); setTo(iso(new Date())); }}>Last month</button>
              <button onClick={() => { const d = iso(new Date()); setFrom(d); setTo(d); }}>Today</button>
            </div>
          </div>
          {txns.length === 0 && <p className="muted">No transactions between {from} and {to}. Add your first one above.</p>}
          <div className="txnList">
            {txns.map(t => (
              <div className="txn" key={t.id}>
                <div className={'badge ' + t.kind}>{t.kind === 'income' ? '↓' : t.kind === 'transfer' ? '⇄' : '↑'}</div>
                <div className="txnMain"><b>{t.description || t.category}</b>
                  <small>{t.date} · {t.category} · {accName(t.accountId)}{t.kind === 'transfer' ? ' → ' + accName(t.toAccountId) : ''}</small></div>
                <strong className={t.kind === 'income' ? 'up' : t.kind === 'expense' ? 'down' : ''}>
                  {t.kind === 'income' ? '+' : t.kind === 'expense' ? '−' : ''}{money(t.amount)}</strong>
                <div className="rowBtns">
                  <button onClick={() => { setEditTxn(t.id); setTxnForm({ date: t.date, amount: t.amount, kind: t.kind, accountId: t.accountId, toAccountId: t.toAccountId || '', category: t.category, description: t.description }); window.scrollTo({ top: 0, behavior: 'smooth' }); }}>Edit</button>
                  <button className="danger" onClick={async () => { if (confirm('Delete this transaction?')) { await api('/api/transactions/' + t.id, { method: 'DELETE' }); loadTxns(); loadAll(); } }}>Delete</button>
                </div>
              </div>
            ))}
          </div>
        </section>

        <section className="card glass span2 reveal">
          <div className="cardHead"><h2>🕘 Agent chat history</h2><button className="primary" onClick={newChat}>+ New chat</button></div>
          <p className="muted">Saved chats live here, separate from the floating agent. Click one to reopen it in the chat window.</p>
          {chats.length === 0 && <p className="muted">No saved chats yet — tap the 🤖 button at bottom-right to start.</p>}
          <div className="historyList">
            {chats.map(c => (
              <div key={c.id} className={'historyItem' + (c.id === chatId ? ' active' : '')} onClick={() => openChat(c.id)}>
                <span>{c.title}</span><small>{c.count} messages</small>
                <button className="danger" onClick={async e => { e.stopPropagation(); await api('/api/chats/' + c.id, { method: 'DELETE' }); if (c.id === chatId) { setChatId(null); setMessages([]); } loadAll(); }}>Delete</button>
              </div>
            ))}
          </div>
        </section>
      </main>
      {chatOpen && (
        <div className="floatChat glass" style={{position:'fixed',right:22,bottom:96,width:'min(380px,calc(100vw - 32px))',height:'min(540px,calc(100vh - 130px))',zIndex:1000,borderRadius:24,padding:16,display:'flex',flexDirection:'column',background:'rgba(18,22,42,.92)',border:'1px solid rgba(255,255,255,.22)',boxShadow:'0 24px 60px rgba(0,0,0,.55)',backdropFilter:'blur(16px)'}}>
          <div className="floatHead">
            <strong>🤖 Kaasu Agent</strong>
            <div className="rowBtns">
              <button title="New chat" onClick={newChat}>+</button>
              <button title="Minimize" onClick={() => setChatOpen(false)}>—</button>
            </div>
          </div>
          <div className="messages floatMessages" ref={messagesBoxRef}>
            {messages.length === 0 && <div className="msg assistant">Hi Rajasekaran! Ask me about your money — "What is my total balance?", "How much did I spend this month, and on what?"</div>}
            {messages.map((m, i) => <div key={i} className={'msg ' + m.role}>{m.text || '…'}</div>)}
            <div ref={messagesEndRef} />
          </div>
          <div className="chatBar">
            <input ref={chatInputRef} value={chatInput} onChange={e => setChatInput(e.target.value)}
              onKeyDown={e => e.key === 'Enter' && sendChat()} placeholder="Ask Kaasu about your money…" disabled={busy} />
            <button className="primary" onClick={sendChat} disabled={busy}>{busy ? '…' : 'Send'}</button>
          </div>
        </div>
      )}
      <button className="floatBtn" title="Kaasu Agent" style={{position:'fixed',right:22,bottom:22,width:62,height:62,borderRadius:'50%',fontSize:28,zIndex:1000,background:'linear-gradient(135deg,#7c5cff,#00b894)',color:'#fff',border:'1px solid rgba(255,255,255,.4)',boxShadow:'0 18px 40px rgba(0,0,0,.5)',cursor:'pointer'}} onClick={() => { setChatOpen(o => !o); setTimeout(() => chatInputRef.current?.focus(), 50); }}>
        {chatOpen ? '—' : '🤖'}
      </button>
      <footer className="foot">Kaasu (காசு) · React + ASP.NET Core + Ollama · data saved in backend/data/*.json</footer>
    </div>
  );
}
