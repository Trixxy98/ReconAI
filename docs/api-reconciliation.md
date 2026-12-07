# Reconciliation runs API

A run applies the [matching engine](matching.md) to one bank account over one period and stores the
result as **suggestions**. Nothing is confirmed: confirming or rejecting is a human decision (week 7).

| Method | Path | Policy | Purpose |
|---|---|---|---|
| POST | `/api/v1/reconciliation-runs` | OperateReconciliation (Finance Officer) | Start a run |
| GET | `/api/v1/reconciliation-runs?bankAccountId=` | ReadRecords | Latest 50 runs with summaries |
| GET | `/api/v1/reconciliation-runs/{id}` | ReadRecords | Run summary |
| GET | `/api/v1/reconciliation-runs/{id}/matches?status=&method=&ambiguous=&page=&pageSize=` | ReadRecords | Suggestions with both transactions and evidence |

## Start a run

```json
POST /api/v1/reconciliation-runs
{ "bankAccountId": "…", "periodStart": "2026-07-01", "periodEnd": "2026-12-31" }
```

| Status | When |
|---|---|
| 201 | Run completed; body is the summary |
| 400 | Period end before start, or longer than 366 days |
| 404 | Bank account not found (or another organisation's) |
| 422 | No unconfirmed transactions in the period |

**Scope.** Bank transactions dated inside the period; cashbook transactions inside the period widened by
the engine's reference window (31 days) on each side, so a cheque written on 29 June that clears on
2 July still matches. Transactions already in a confirmed (`Matched`) pair are left out.

**Re-running.** A new run over an overlapping period marks older runs `Superseded` and their open
suggestions `Superseded`. Nothing is deleted, and confirmed and rejected decisions are kept.

**Reproducibility.** Each run stores `engineVersion` and the engine options (jsonb). Each suggestion stores
its rule, score, ambiguity flag, competing-candidate count and evidence (date gap, reference
equal/similar/conflict, description similarity).

**Audit.** `ReconciliationRunCompleted` (candidate counts, suggestions, ambiguous) and
`ReconciliationRunSuperseded`, written in the same database transaction as the run.

## Summary

Computed from the database at read time, so it reflects reviews made after the run:

| Field | Meaning |
|---|---|
| `bankTransactions`, `cashbookTransactions` | In the period |
| `suggested`, `ambiguous`, `matched`, `rejected`, `superseded` | Suggestions of this run by status |
| `unmatchedBank`, `unmatchedCashbook` (+ `…Amount`) | In the period, not confirmed anywhere and not suggested in this run |
| `byRule` | Suggestions per matching rule |

Invariant (tested): `bankTransactions = suggested + confirmed elsewhere + unmatchedBank`.

Synthetic dataset, full period, on PostgreSQL: 4,523 suggestions (69 ambiguous), 467 bank and 379
cashbook unmatched, about 1.4 s.
