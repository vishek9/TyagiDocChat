# TyagiDocChat

**Chat with your documents — with citations.**

**Live demo:** https://tyagidocchat.onrender.com/ (free tier — first load may take ~1 minute to wake) An open-source Retrieval-Augmented
Generation (RAG) demo built by **Vishek Tyagi** with ASP.NET Core (.NET 8).

Upload documents, ask questions in plain language, and get answers grounded in
your files, each with numbered source citations. It runs **completely free and
locally by default** — no API keys, no paid services — and can optionally use
Ollama (local LLM) or Azure OpenAI for generated answers.

> All sample documents in this repo are fictional and invented for the demo.

<!-- Screenshot placeholder: add docs/screenshot.png after first run -->

## Features

- 📄 Upload `.txt`, `.md`, `.csv` and text-based `.pdf` documents (or paste text)
- ✂️ Sentence-aware chunking with overlap
- 🔎 Local TF-IDF index (zero-dependency "embedding" fallback) with cosine-similarity search
- 💬 Chat endpoint returning an answer **plus source citations** (document, chunk, score, snippet)
- 🕘 Chat history per session, persisted to a local JSON store
- 📊 Dashboard stats: documents, chunks, chats, sessions
- 🔌 Pluggable answer providers: `extractive` (default, free) · `ollama` · `azure-openai`
- 🔐 Secrets only via environment variables — see `.env.example`

## Architecture

```mermaid
flowchart LR
    U[Browser UI] -->|upload| API[ASP.NET Core Web API]
    U -->|question| API
    API --> CH[Chunker]
    CH --> IDX[TF-IDF index]
    API --> RET[Retriever: cosine search]
    IDX --> RET
    RET -->|top chunks| GEN{Answer provider}
    GEN -->|default| EXT[Extractive, local & free]
    GEN -->|optional| OLL[Ollama local LLM]
    GEN -->|optional| AZ[Azure OpenAI]
    GEN --> ANS[Answer + citations]
    ANS --> U
    API --> STORE[(JSON store: docs + chat history)]
```

## Run it

Prerequisite: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (free, open source).

```bash
cd src/TyagiDocChat.Api
dotnet run
```

Then open the URL printed in the console (usually `http://localhost:5000`).
Three fictional sample documents are indexed automatically on first run, so you
can immediately ask e.g. *"How many days of annual leave do employees get?"*

### API

| Method | Route | Purpose |
|---|---|---|
| GET | `/api/health` | Status + active answer provider |
| GET | `/api/stats` | Dashboard counts |
| GET | `/api/documents` | List indexed documents |
| POST | `/api/documents` | Upload a file (multipart, field `file`) |
| POST | `/api/documents/text` | Add a document from pasted text |
| DELETE | `/api/documents/{id}` | Remove a document |
| POST | `/api/search` | Raw retrieval: `{ "query": "...", "topK": 5 }` |
| POST | `/api/chat` | Ask: `{ "question": "...", "sessionId": "optional" }` |
| GET | `/api/chat/history?sessionId=...` | Chat history |

### Optional LLM providers

```bash
# Local LLM with Ollama (free)
LLM_PROVIDER=ollama OLLAMA_MODEL=llama3.1 dotnet run

# Azure OpenAI (keys from environment only, never commit them)
LLM_PROVIDER=azure-openai \
AZURE_OPENAI_ENDPOINT=https://your-resource.openai.azure.com \
AZURE_OPENAI_API_KEY=... \
AZURE_OPENAI_DEPLOYMENT=gpt-4o-mini \
dotnet run
```

## Deploy for free

- **Render** (free web service): use the included `Dockerfile`, set no env vars
  for the free extractive mode. Note the free tier sleeps when idle and the
  JSON store is ephemeral.
- **Azure App Service F1** (free): publish with
  `dotnet publish -c Release` and deploy the output; F1 has CPU/memory quotas
  suitable for a demo.
- **Any Docker host**: `docker build -t tyagidocchat . && docker run -p 8080:8080 tyagidocchat`

## Roadmap

- [ ] Angular frontend (the current UI is dependency-free HTML/JS served by the API)
- [ ] Real embedding model (e.g. ONNX MiniLM) + vector store (SQLite-vec / Qdrant)
- [ ] OCR for scanned PDFs
- [ ] Authentication and per-user document collections

## License

[MIT](LICENSE) © Vishek Tyagi
