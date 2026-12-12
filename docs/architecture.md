# Architecture

```
React (frontend)  ──/api/v1──▶  ASP.NET Core (backend)  ──/ai/v1 + internal key──▶  FastAPI (ai-service)
                                     │                                                   │
                                     └──────────── PostgreSQL + pgvector ◀───────────────┘
                                                        SeaweedFS (private documents, S3 API)
```

## Responsibilities

| ASP.NET Core owns | FastAPI owns |
|---|---|
| Auth (JWT), roles, tenant scoping | Extraction, chunking, embeddings |
| Imports, normalisation, deterministic matching | Hybrid retrieval (SQL + keyword + vector), reranking |
| Reconciliation state, approvals, audit | LLM orchestration, structured output validation |
| Every number shown to users | RAG evaluation |

## Security controls implemented so far (Week 1)

| Control | Where |
|---|---|
| JWT auth with `org_id` + role claims | `Infrastructure/Security/JwtTokenService.cs` |
| Tenant identity only from validated claims | `API/Security/CurrentUser.cs` |
| Global EF query filters on every tenant table; unauthenticated → sees nothing (fail closed) | `Infrastructure/Persistence/AppDbContext.cs` |
| Cross-tenant writes rejected in `SaveChanges` | `AppDbContext.EnforceTenantOnWrite` |
| Role policies (ManageOrganization, OperateReconciliation, ReviewMatches, ReadRecords) | `API/Security/Policies.cs` |
| PBKDF2 password hashing (ASP.NET Identity hasher) | `Infrastructure/Security/IdentityPasswordHasher.cs` |
| Login rate limit (10/min/IP), generic error message | `Program.cs`, `AuthService` |
| Append-only audit log (DB trigger blocks UPDATE/DELETE/TRUNCATE) | `InitialSchema` migration |
| Account numbers masked in API responses + audit details | `API/Contracts/Dtos.cs` |
| AI service accepts only the backend (constant-time key check) and requires a tenant header | `ai-service/app/security.py` |
| AI output schema forces `requires_human_approval: true` | `ai-service/app/schemas/investigation.py` |

## Key decisions

- **Money** is `numeric(18,2)` everywhere (`decimal` in C#). Amounts are signed: + money in, − money out.
- **Match status** (`Suggested/Matched/Rejected`) is separate from **investigation status**
  (`Open/Investigating/Resolved`). "Unmatched" is derived: a transaction with no `Matched` row.
- A transaction can be in at most one confirmed match: partial unique indexes
  `ux_matches_*_tx_confirmed WHERE status = 'Matched'`.
- **Imports are idempotent**: unique `(bank_account_id, source, file_hash)` on `import_batches`.
- `document_chunks.organization_id` is denormalised so vector search filters by tenant *before* ranking.
- Embedding dimension is **1024**, for bge-m3 run locally in the AI service
  (`AppDbContext.EmbeddingDimensions` = `AI_EMBEDDING_DIMENSIONS`). The AI service refuses to start if
  they differ. A different model needs a migration and re-embedding every document.
