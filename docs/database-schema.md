# Database schema

Source of truth: `backend/ReconAI.Infrastructure/Persistence/Migrations/`. Names are snake_case.

| Table | Purpose | Notable constraints |
|---|---|---|
| organizations | Tenant | |
| users | Login + role | unique `email` |
| bank_accounts | Company bank accounts | unique `(organization_id, account_number)`, `currency char(3)` |
| import_batches | One uploaded file | unique `(bank_account_id, source, file_hash)` |
| bank_transactions / cashbook_transactions | Imported records | `amount numeric(18,2)`, indexes on date/amount/normalized_reference |
| reconciliation_runs | Session over a period | check `period_end >= period_start` |
| reconciliation_matches | Suggested/confirmed pairs | partial unique on each tx `WHERE status='Matched'`, score in [0,1] |
| documents | Uploaded source files (object key in SeaweedFS) | unique `(organization_id, file_hash)` |
| document_chunks | RAG chunks | `embedding vector(1024)` (bge-m3) + generated `search_vector tsvector` (GIN) for keyword search + HNSW cosine index, unique `(document_id, chunk_index)` |
| investigations | Discrepancy investigations; unique (run_id, bank_transaction_id) | 
| investigation_evidence | Retrieved chunks per investigation | unique `(investigation_id, document_chunk_id)` |
| ai_recommendations | AI output + model version, raw JSON | |
| audit_logs | Append-only history | trigger blocks UPDATE/DELETE/TRUNCATE |

Every table except `audit_logs` and `organizations` carries `organization_id` and is covered by a
global tenant filter.
