# Investigations API (week 6)

An investigation explains **one unmatched bank transaction of a completed reconciliation run** (proposal §4,
use case 1). The facts and candidate records come from the database and deterministic rules. The AI
analysis (week 6 days 2–3) only explains them. Nothing here confirms a match or posts an adjustment.

| Method | Endpoint | Policy | Purpose |
|---|---|---|---|
| POST | `/api/v1/investigations` | OperateReconciliation | Open an investigation for `{runId, bankTransactionId}`. Returns 201 and `{id}`, or 200 with the existing id |
| GET | `/api/v1/investigations?runId=` | ReadRecords | List (latest 500) |
| GET | `/api/v1/investigations/{id}` | ReadRecords | Facts, exception and candidates |

Rules:
- Only a bank transaction that the run left unmatched can be investigated. Anything else (suggested,
  matched, cashbook side, a run that is not Completed) returns 422; an unknown run returns 404.
- One investigation per bank transaction per run, enforced by a unique index. Opening it again returns
  the existing investigation.
- Everything is scoped to the caller's organisation (global query filter); another organisation gets 404.
- Audit action: `InvestigationOpened`.

## Details

```json
{
  "bankTransaction": {"date": "2026-07-03", "amount": -521.13, "description": "IBG DR GEMILANG AUTO PART"},
  "exception": {"type": "AmountMismatch", "reason": "The cashbook has reference INV202615155 for 251.13 ...",
                "amountDifference": 270.00},
  "candidates": [{
    "record": {"date": "2026-07-03", "amount": -251.13, "voucherNo": "PV-00033",
               "description": "Payment to Gemilang Auto Parts INV-2026-15155"},
    "facts": {"amountDifference": 270.00, "dateDifferenceDays": 0, "digitsTransposed": true,
              "referenceEqual": true, "nameSimilarity": 0.75,
              "signals": ["amount_digits_transposed", "reference_equal", "name_similar", "same_date"]}
  }]
}
```

The exception is recomputed on every read. It is `null` when the transaction is no longer unmatched,
for example after a later approval.

## Candidate records (`CandidateFinder`)

Candidates are cashbook records that could explain the transaction. They are leads for a person, not
matches. The search is deliberately wider than the matching engine, which needs equal amounts:

- **Scope:** same bank account, same sign, within 14 days. Records already matched, or suggested in this
  run, are excluded.
- **A record is kept** when at least one of these holds:
  - the amount is equal;
  - the digits are transposed (same digits in a different order, so the difference divides by 9;
    policy POL-04);
  - the reference is equal or similar;
  - the names are similar (≥ 0.3).
- **Order:** equal amount, then reference, then transposition, then name similarity, then the closest
  date. At most 5 are returned.
- **Facts:** every difference is computed in decimal by the backend. `signals` lists which facts agree.
  This is the deterministic evidence shown instead of an AI "confidence".
