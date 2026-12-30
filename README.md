# Kaasu (காசு)

A full-stack personal finance app with an AI agent, built with **ASP.NET Core (.NET) + React (Vite)** and a local LLM via **Microsoft.Extensions.AI (`IChatClient`) + Ollama (llama3.2)**.

## Features
- Multiple accounts: add, edit, delete; balances calculated from opening balance + transactions
- Transactions: income / expense / transfer, categories, date filters (defaults to last month)
- Dashboard: bento grid, glassmorphism, kinetic typography hero, scroll animations, micro-interactions
- **Themes**: Midnight, Ocean, Sunset, Forest, Light — preference saved in the browser and restored on next visit
- **Floating AI agent** (bottom-right, minimizable, auto-scrolls to latest message) with saved chat history in a separate card
- Storage: backend JSON files (`backend/data/`) — no database install needed

## Key design decision: accurate AI answers
Small LLMs are bad at arithmetic and tend to agree with numbers the user suggests.
Kaasu solves this with a production pattern:

1. **Deterministic answers first** — common money questions (balance, category spend, this/last month totals) are answered directly by C# from the transactions, always naming the time period. No model involved, so answers cannot flip-flop.
2. **Grounded LLM for open questions** — the model receives a snapshot of pre-computed exact figures and is instructed to never calculate, only explain (temperature 0).

Rule: *C# does all maths; the LLM only reads and explains.*

## Run it
Prerequisites: .NET SDK, Node.js, Ollama with `ollama pull llama3.2`.

```powershell
# Terminal 1 - backend (port 5120)
cd finance-app\backend
dotnet run

# Terminal 2 - frontend (port 5174)
cd finance-app
npm install
npm run dev
```

Open http://localhost:5174

## What I learned
- Streaming LLM responses end-to-end (API -> React reader)
- Grounding an agent in real application data
- Why deterministic code should own numbers in AI products
- Chat history persistence and per-chat state
