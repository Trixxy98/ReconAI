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

## Exceptions

`GET /api/v1/reconciliation-runs/{id}/exceptions?side=Bank|Cashbook&type=&page=&pageSize=` lists every
unmatched transaction of the run with a type and a plain-English reason. `counts` covers the whole run
(count and amount per side and type); `items` is one page of the filtered list. It is computed at read
time, so a pair rejected after the run shows up here immediately. Code:
`Application/Reconciliation/ExceptionClassifier.cs`.

| Side | Type | Rule (first that applies) |
|---|---|---|
| Bank | AmountMismatch | An open cashbook entry has the same reference and direction within 7 days, but a different amount. The counterpart and the difference are returned |
| Bank | BankCharge | Debit ≤ RM500 whose description contains a fee word (CHARGES, CHG, FEE, DUTY, COMMISSION, …) |
| Bank | MissingLedgerEntry | Anything else: direct debits, interest, unrecorded receipts |
| Cashbook | DuplicatePosting | Identical (date, amount, reference, description) to another cashbook entry that is matched |
| Cashbook | AmountMismatch | Mirror of the bank rule |
| Cashbook | OutstandingCheque | Payment with a cheque reference (`CHQ` + 6 or more digits) |
| Cashbook | DepositInTransit | Receipt dated within 7 days of period end |
| Cashbook | Unexplained | No rule applies; needs investigation |

The classifier uses structure only: direction, size, cheque numbers, distance to period end and
counterpart references. It never reads exception words a description may contain (the synthetic cashbook
literally says "Deposit in transit"). A type is a starting point for the investigation in weeks 5–6, not a
conclusion.

**Measured** (`ExceptionEvaluationTests`): 845 of 845 ground-truth exceptions typed correctly, and 101 of
101 amount mismatches linked to the right counterpart. This is an easy case: in the generator the types are
cleanly separable (every outstanding cheque and deposit in transit falls in the last 5 days). The unit
tests in `ExceptionClassifierTests` cover the hard edges instead: large "fee" debits, receipts worded
"deposit in transit" in mid-period, mismatches in the wrong direction or 29 days apart, and duplicates where
neither copy is matched.
