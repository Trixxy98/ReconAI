# Roadmap (8-week MVP)

| Week | Scope | Status |
|---|---|---|
| 1 | Monorepo, Docker Compose, schema + migration, JWT auth, roles, tenant isolation, audit, skeleton AI service, React login/dashboard | ✅ Done |
| 2 | **Synthetic dataset generator + ground truth**, bank/cashbook CSV/XLSX import, validation, normalisation, duplicate-import detection | ✅ Done |
| 3 | Matching rules 1–5, unmatched list, results dashboard → **M1** | ✅ Done |
| 4 | Document upload → object storage (SeaweedFS), extraction, chunking, embeddings (bge-m3), pgvector | ✅ Done |
| 5 | Hybrid retrieval, reranking, context assembly, LLM integration | ✅ Done |
| 6 | Unmatched → RAG investigation, citations, uncertainty → **M2** | ✅ Done |
| 7 | Approve/reject workflow, investigation status, audit coverage, permission checks | 🚧 In progress |
| 8 | Evaluation (matching + RAG metrics), hallucination & tenant-isolation tests, deploy → **M3** | |

Change from the proposal: the synthetic dataset and ground truth move from week 8 to week 2 so that
matching (week 3) and RAG (weeks 4–6) can be measured as they are built.

## Week 2: daily breakdown

Work proceeds one day at a time, with a review after each day.

| Day | Task | Status |
|---|---|---|
| 1 | Synthetic generator: bank statement + cashbook CSVs covering all section 17 scenarios (`tools/datagen/`) | ✅ Done |
| 2 | Ground-truth export (per-row labels + expected match pairs) and dataset summary | ✅ Done |
| 3 | Backend import endpoints: CSV/XLSX upload, column mapping, validation, import batches | ✅ Done |
| 4 | Normalisation of descriptions and references for matching; more amount formats (RM prefix, DR/CR, brackets) | ✅ Done |
| 5 | Overlapping-statement / duplicate-row detection + import and transaction pages in the frontend | ✅ Done |

Week 3 (matching engine) gets its own daily breakdown when it starts.

## Week 3: daily breakdown

Targets from proposal section 13: matching precision ≥ 98%, recall ≥ 90%, false-positive rate ≤ 2%,
unmatched-detection recall ≥ 95%, all measured against `datasets/ground-truth`.

| Day | Task | Status |
|---|---|---|
| 1 | Matching engine: rules 1–5 (section 12), scoring, one-to-one assignment, ambiguity flag; evaluation test against ground truth | ✅ Done |
| 2 | Reconciliation runs: persist suggestions, `POST /reconciliation-runs`, run summary, audit | ✅ Done |
| 3 | Exceptions: unmatched list with classification (bank charge, missing ledger entry, outstanding cheque, deposit in transit, duplicate posting, amount mismatch) | ✅ Done |
| 4 | Frontend: start a run, review suggestions (rule, score, evidence), unmatched list | ✅ Done |
| 5 | Results dashboard (database totals) and evaluation report → **M1** | ✅ Done |

### Milestone M1 (end of week 3)

All four section 13 matching targets are met on the synthetic dataset, in both the full and the
no-bank-reference scenario. See [`evaluation/matching-report.md`](evaluation/matching-report.md), which a test
regenerates and keeps in sync.

Open items found on the way, for later weeks:

- Exception classification drops to about 76% without bank references, because amount mismatches are
  paired only through a shared reference. A fallback (same counterparty and date, different amount)
  would help.
- Some bank rows carry a date (`010726`) in the reference column. It is treated as a conflicting
  reference and lowers the score of correct pairs (still matched). Normalisation could drop date-like
  references.
- The synthetic data is easier than real statements; a real-data (anonymised) evaluation is still needed.
- ~~Choose a MinIO replacement and the embedding model~~: decided 2026-12-10, SeaweedFS (free,
  self-hosted, Apache-2.0) and bge-m3 run locally (1024 dimensions, multilingual incl. Malay).

## Week 4: daily breakdown

Decisions: **SeaweedFS** for object storage (free and self-hosted; "S3" is only the protocol, so nothing
is paid to a cloud provider) and **bge-m3** embeddings run inside the AI service, so document text never
leaves the system.

| Day | Task | Status |
|---|---|---|
| 1 | SeaweedFS in Docker Compose, storage abstraction, document upload/list/download API (validation, dedupe, tenant-scoped keys, audit) | ✅ Done |
| 2 | AI service: text extraction (PDF, DOCX, TXT/MD) and chunking with page and section metadata | ✅ Done |
| 3 | bge-m3 embeddings in the AI service; migrate `document_chunks.embedding` to vector(1024) | ✅ Done |
| 4 | Ingestion pipeline: backend triggers processing, status Uploaded → Processing → Ready/Failed; documents page in the frontend | ✅ Done |
| 5 | Synthetic documents (policies, remittance advice, receipts tied to the dataset) and a tenant-filtered retrieval smoke test | ✅ Done |

Week 4 result: documents go from upload to searchable passages on this server. In the retrieval smoke
test (`docs/evaluation/retrieval-smoke.md`), dense search alone finds the right document first for 87% of
38 questions and in the top 5 for all of them. A canary document of another organisation is never
returned to Demo Trading.

Found on the way, for week 5:
- Policies and historical cases on the same topic compete (e.g. "stale cheque" policy vs the stale cheque
  case). Filtering by document type, or a reranker, should separate them.
- Exact identifiers (invoice numbers) are a weak spot of dense vectors: one remittance-advice question
  ranked a receipt first. Hybrid search (dense + keyword/BM25) is the planned fix.
- `hnsw.iterative_scan = relaxed_order` (pgvector 0.8) is needed so a tenant-filtered HNSW search still
  returns k rows; the week 5 search must set it.
- The dev database still holds three ad-hoc test files from day 4 (`policy4.pdf`, `policy.docx`,
  `advice.md`); the smoke test searches only the dataset documents. There is no delete endpoint yet.

## Week 5: daily breakdown

Decisions (2026-12-14): the LLM sits behind one interface with two providers, **Claude** (Anthropic API,
the user's main choice) and **Ollama** (local, free, default model `qwen3:4b`), chosen in `.env`. Keyword
search uses PostgreSQL full-text search (built in, free); the reranker runs locally like the embeddings.

| Day | Task | Status |
|---|---|---|
| 1 | Keyword search (PostgreSQL full-text, `simple` config for English, Malay and identifiers) and hybrid retrieval in the AI service: `POST /ai/v1/retrieval/search`, tenant filter in SQL, document-type filter, reciprocal rank fusion; dense vs keyword vs hybrid measured | ✅ Done |
| 2 | Local reranker (bge-reranker-v2-m3, pinned and hash-checked), duplicate removal; measured against day 1 | ✅ Done |
| 3 | Context assembly: bounded evidence context with source ids; backend search API for users with citations (FR08) | ✅ Done |
| 4 | LLM integration: provider interface (Claude, Ollama), structured output, citation validation, untrusted-document handling; policy question answering with citations | ✅ Done |
| 5 | Evaluation of answers (citation correctness, "no policy found" behaviour) with fake and real providers; docs | ✅ Done |

## Week 6: daily breakdown

Goal (M2, proposal §4 use cases 1–2, §7, §10–11): a user opens an investigation for an unmatched bank
transaction. The AI explains it from records, policies, past cases and supporting documents, with
citations, conflicts and limitations. It never decides.

Ground rules carried from the proposal:
- **Numbers come from the database.** Candidate records, amount and date differences, and the exception
  type are computed in the backend (decimal) and given to the AI as facts. The AI may cite them, never
  compute new ones.
- **Records are cited too.** Transaction facts become sources R1..Rn, next to document sources S1..Sn.
  Both kinds of citation and every number are checked, as in week 5.
- **No made-up confidence.** The proposal's example `confidence: 0.91` would be an uncalibrated LLM guess.
  We show deterministic signals instead (match rule and score, which facts agree, number of independent
  sources), and keep retrieval relevance separate (proposal §10 note).
- **Suggested actions** come from a fixed list (for example "review candidate match", "prepare bank charge
  adjustment for approval", "ask bank for remitter details", "no action: timing difference"). They are
  suggestions only. Approve/reject and resolve are week 7.

| Day | Task | Status |
|---|---|---|
| 1 | Investigation facts (backend, no LLM): open an investigation for an unmatched bank transaction (`POST /api/v1/investigations`, `GET /investigations/{id}`); SQL candidate cashbook records (amount, date window, reference/name similarity) with computed differences and the exception type; tests | ✅ Done |
| 2 | AI analysis (`POST /ai/v1/investigations/analyze`): retrieval queries built from the transaction (policies, historical cases, supporting documents by reference or counterparty), record sources R1..Rn + document sources S1..Sn, investigation prompt (§11) and strict schema, citation and number checks, fixed action list | ✅ Done |
| 3 | Backend orchestration: `POST /investigations/{id}/analyze` stores evidence (`investigation_evidence`), the validated result and model or prompt version (`ai_recommendations`), status Investigating, audit; tenant re-check; one analysis at a time per investigation | ✅ Done |
| 4 | Investigation workspace (frontend): "Investigate" from the unmatched list; transaction facts and candidates (from the database), AI analysis with linked citations, conflicts, limitations, deterministic evidence signals, "requires human review" | ✅ Done |
| 5 | Evaluation on the ground-truth exceptions (each scenario type: right candidate, right policy or case cited, uncertainty when evidence is missing), conflicting-document and prompt-injection cases, tenant isolation; M2 acceptance check; docs | ✅ Done |

### Milestone M2 (end of week 6)

M2 means "the AI investigates unmatched transactions using retrieved evidence" (proposal §20). These are
the proposal's MVP checklist items for M2:

| Item | Evidence |
|---|---|
| User can request an AI investigation for an unmatched item | "Investigate" on bank exceptions, workspace, `POST /investigations/{id}/analyze`. Tested in the browser with qwen3:4b. |
| AI retrieves relevant documents and returns source citations | Expected document retrieved 18/18, cited 17/18. Every kept statement cites known R/S ids, and every number is in what it cites. |
| AI explains uncertainty and conflicting evidence | Limitations 5/6 when evidence is missing; conflicts listed. The planted conflicting advice was **not** named (gap below). |
| Only the organisation's data | Tenant check 20/20 (no foreign source, no canary). The backend re-checks every source. |
| AI never decides | No confidence score. Suggested actions come from a fixed list, limited by the rule type. `requiresHumanApproval` is always true. There is no approve/post endpoint (week 7). |

**M2 is met**, with these open items:

- **Conflicting documents:** a second document that contradicts the first was ignored (CONF-DOC). A
  deterministic comparison (amounts in documents that share the transaction's reference) could flag it
  without the LLM.
- **Faithfulness:** checked for numbers only. A semantic review of the statements belongs in week 8.
- **Claude:** not yet evaluated on the same cases (needs a key in `.env`).
- **PostgreSQL integration tests:** backend tests use the in-memory provider. One query bug (ordering after
  projection) was found only in Docker, and replacing evidence under the unique index on re-analysis had to
  be checked there by hand.
- **Investigations from evaluation runs:** `investigation_eval.py` opens real investigations (Open status)
  in the demo data.

## Week 7: daily breakdown

Goal (proposal FR10, FR11, §5 roles, MVP checklist "authorized user can approve or reject a suggested
match" and "all key actions and decisions are recorded in audit history"): people decide, the system
records who decided what, on which evidence, and when.

Decisions (2026-12-23):
- **Maker-checker.** The proposal disagrees with itself: use case 1 has the finance officer approving,
  and the roles table has the finance manager approving. We follow segregation of duties:
  - a Finance Officer proposes (a match from an investigation, or a resolution);
  - a Finance Manager approves or rejects it;
  - nobody approves their own proposal. The check uses the user id, not only the role.
  - For engine suggestions the matching rules are the "maker" and the manager is the checker.
- **Bulk approval for unambiguous suggestions only.** A manager may approve every non-ambiguous suggestion
  of one rule in one decision (for example rule 1, 3,329 pairs). Each pair is still audited. Ambiguous
  suggestions are decided one by one.

Ground rules:
- **The AI never decides.** Approving a match sets its status. Nothing posts to a ledger or changes a
  balance (out of MVP scope). A resolution such as "bank charge adjustment" records that the adjustment is
  to be made in the accounting system, by whom and why.
- **Decisions survive re-runs.** Confirmed matches are already kept by later runs (week 3). Pending
  proposals and rejections must be kept too.
- **One transaction, one confirmed match.** Approving a pair supersedes the competing suggestions for
  either transaction, in the same transaction scope, with an optimistic status check.
- **Every decision records the AI analysis it saw, if any.** This measures the proposal's "human
  acceptance rate" (§13) without letting the AI act.

| Day | Task | Status |
|---|---|---|
| 1 | Match review (backend): approve or reject a suggestion (manager; a reason is required to reject); bulk-approve the unambiguous suggestions of one rule; competing suggestions superseded; decisions kept across runs; audit per pair; tests | ⏭ Next |
| 2 | Investigation proposals (backend): the officer proposes a resolution (match to a candidate record, or a resolution type from the fixed action list) with a note; status Investigating → Pending approval; the manager approves (→ Resolved, the match becomes Matched) or rejects (→ Investigating, with a reason); maker ≠ checker; `investigation_reviews` history with the AI recommendation followed or not; migration; tests | |
| 3 | Frontend: suggestion review with approve/reject and "approve all unambiguous rule-N suggestions" (with count and amount before confirming); proposal form in the investigation workspace; manager approvals queue; status and history timeline; actions hidden or disabled by role | |
| 4 | Permission and audit coverage: an automated matrix of every endpoint × role; a test that every state-changing endpoint writes an audit entry; audit log filters (entity, user, action, date); PostgreSQL integration tests for the decision queries (open item from M2) | |
| 5 | End to end in the browser: run → bulk approve → investigate → AI analysis → propose → manager approves → re-run keeps the decisions → audit trail; dashboard counts (pending approvals, unresolved discrepancies, human acceptance rate); MVP checklist status; docs | |
