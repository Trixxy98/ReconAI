# ReconAI: AI-Powered Bank Reconciliation & Investigation Platform

An AI-powered bank reconciliation platform combining deterministic transaction matching, hybrid
Retrieval-Augmented Generation (RAG) and financial document intelligence to investigate unmatched
transactions, retrieve supporting evidence and generate explainable recommendations with
human-in-the-loop approval.

> **Core rule:** the LLM never reconciles records, alters balances or posts adjustments. Matching and
> all numbers come from deterministic backend logic; every decision needs an authorised human.

## Stack

| Layer | Tech | Folder |
|---|---|---|
| Frontend | React 19 + TypeScript + Tailwind v4 (Vite) | `frontend/` |
| Financial backend | ASP.NET Core 10 Web API, EF Core, clean architecture | `backend/` |
| AI service | Python 3.12 + FastAPI (uv) | `ai-service/` |
| Database | PostgreSQL 17 + pgvector | `infrastructure/postgres/` |
| Object storage | S3-compatible, private bucket `reconai-documents` (MinIO planned, see note) | |
| Orchestration | Docker Compose | `docker-compose.yml` |

## Quick start (Docker)

```bash
cp .env.example .env        # then replace every value
docker compose up --build
```

| Service | URL |
|---|---|
| Web app | http://localhost:3000 |
| Backend API | http://localhost:5080 (OpenAPI: `/openapi/v1.json`) |
| AI service | http://localhost:8000 (internal; docs at `/docs` in Development) |

Development seed users (synthetic org **Demo Trading Sdn Bhd**), password = `SEED_DEFAULT_PASSWORD`:

| Email | Role |
|---|---|
| `admin@demo.test` | Admin |
| `officer@demo.test` | Finance Officer |
| `manager@demo.test` | Finance Manager |
| `auditor@demo.test` | Auditor |
| `admin@other.test` | Admin of a *second* org, used to test tenant isolation |

## Local development (without containerising the apps)

```bash
docker compose up -d postgres                          # infra only

cd backend && dotnet run --project ReconAI.API          # http://localhost:5080, migrates + seeds on start
cd ai-service && cp .env.example .env && uv run uvicorn app.main:app --reload --port 8000
cd frontend && npm install && npm run dev               # http://localhost:5173 (proxies /api → :5080)
```

> **Object storage:** documents are stored in **SeaweedFS** (free, self-hosted, Apache-2.0) through its
> S3-compatible API on `127.0.0.1:8333`. "S3" is only the protocol: nothing goes to a cloud provider.
> Set `STORAGE_ACCESS_KEY` and `STORAGE_SECRET_KEY` in `.env`; the backend creates the bucket on startup.

## Synthetic data

```bash
python3 tools/datagen/datagen.py --seed 42      # bank statement, cashbook and ground truth
```

See [`docs/datasets.md`](docs/datasets.md) for the file formats, labels and scoring rules.

## Tests

```bash
cd backend && dotnet test
cd ai-service && uv run pytest && uv run ruff check .
cd frontend && npm run build && npm run lint
cd tools/datagen && uv run --no-project --with pytest pytest
```

## Database migrations

```bash
cd backend
dotnet ef migrations add <Name> -p ReconAI.Infrastructure -s ReconAI.API -o Persistence/Migrations
```

EF Core owns the whole schema, including `document_chunks` (pgvector). The AI service reads and writes
those tables but does not create them.

## Roadmap

See [`docs/roadmap.md`](docs/roadmap.md). Status: **Weeks 1–4 done**. Milestone M1: import, normalisation,
deterministic matching (rules 1–5), exception classification and a results dashboard. Week 4: document
storage (SeaweedFS), extraction, chunking and local bge-m3 embeddings, processed in the background.

| Document | Contents |
|---|---|
| [`docs/matching.md`](docs/matching.md) | Matching rules, score and assignment |
| [`docs/evaluation/matching-report.md`](docs/evaluation/matching-report.md) | Generated evaluation against the proposal's targets |
| [`docs/api-imports.md`](docs/api-imports.md), [`docs/api-reconciliation.md`](docs/api-reconciliation.md), [`docs/api-documents.md`](docs/api-documents.md) | APIs |
| [`docs/document-processing.md`](docs/document-processing.md) | Text extraction, chunking and local bge-m3 embeddings for RAG |
| [`docs/api-investigations.md`](docs/api-investigations.md) | Investigations of unmatched transactions: facts and candidate records |
| [`docs/llm.md`](docs/llm.md) | LLM providers (Claude, Ollama), grounded policy answers and their checks |
| [`docs/api-search.md`](docs/api-search.md) | Evidence search with citations (FR08) and the LLM evidence context |
| [`docs/retrieval.md`](docs/retrieval.md) | Hybrid retrieval: dense, BM25 keyword, fusion, tenant filter |
| [`docs/evaluation/retrieval-smoke.md`](docs/evaluation/retrieval-smoke.md) | Generated retrieval smoke test (quality and tenant isolation) |
| [`docs/normalization.md`](docs/normalization.md), [`docs/datasets.md`](docs/datasets.md) | Normalisation, synthetic data and ground truth |

## Data policy

Use synthetic data only. Never upload real employer/customer bank records to an external LLM or
embedding provider without explicit authorisation. Illustrative policies are not real Malaysian
regulatory or accounting requirements.
