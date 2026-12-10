# Roadmap (8-week MVP)

| Week | Scope | Status |
|---|---|---|
| 1 | Monorepo, Docker Compose, schema + migration, JWT auth, roles, tenant isolation, audit, skeleton AI service, React login/dashboard | ✅ Done |
| 2 | **Synthetic dataset generator + ground truth**, bank/cashbook CSV/XLSX import, validation, normalisation, duplicate-import detection | ✅ Done |
| 3 | Matching rules 1–5, unmatched list, results dashboard → **M1** | ✅ Done |
| 4 | Document upload → MinIO, extraction, chunking, embeddings, pgvector. **Choose embedding model** | |
| 5 | Hybrid retrieval, reranking, context assembly, LLM integration | |
| 6 | Unmatched → RAG investigation, citations, uncertainty → **M2** | |
| 7 | Approve/reject workflow, investigation status, audit coverage, permission checks | |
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
- Unchanged from earlier: choose a MinIO replacement and the embedding model before week 4.
