# Synthetic datasets and ground truth

Everything under `datasets/` is fictional and reproducible:

```bash
python3 tools/datagen/datagen.py --seed 42     # default: 5,200 events, Jul–Dec 2026
```

| Path | Content |
|---|---|
| `bank-statements/synthetic_bank_statement.csv` | `Date (DD/MM/YYYY), Description, Reference, Debit, Credit, Balance` |
| `cashbook/synthetic_cashbook.csv` | `Date (YYYY-MM-DD), Voucher No, Description, Reference, Receipt, Payment` |
| `ground-truth/expected_matches.csv` | Pairs the deterministic engine should match |
| `ground-truth/bank_labels.csv` | Expected status and exception type for every bank row |
| `ground-truth/cashbook_labels.csv` | Same for every cashbook row |
| `ground-truth/summary.json` | Seed, SHA-256 of both CSVs, counts |
| `ground-truth/investigation_cases.csv` | 20 investigation evaluation cases (bank row, variant, expected actions and documents); hand-written, see `docs/llm.md` |

## Row-number convention

All ground-truth references use **1-based data-row numbers, header excluded**: the first transaction
in a file is row 1. The backend stores the same number as `SourceRowNumber` when it imports a file, so
ground truth joins to imported transactions on `(file, row_number)`.

If you edit a CSV by hand, its SHA-256 will no longer match `summary.json` and the labels are void.
Regenerate it instead.

## Labels

`expected_status` is `MATCHED` or `UNMATCHED`. Every `UNMATCHED` row has an `exception_type`:

| exception_type | Side | Meaning | Expected handling |
|---|---|---|---|
| `BANK_CHARGE` | bank | Fee not yet in the cashbook | Record in cashbook (human) |
| `MISSING_LEDGER_ENTRY` | bank | Direct debit, interest or unidentified credit | Investigate, then record |
| `AMOUNT_MISMATCH` | both | Same payment, wrong amount keyed in the cashbook | Investigate and correct |
| `DUPLICATE_POSTING` | cashbook | Second copy of a posting | Reverse the duplicate |
| `OUTSTANDING_CHEQUE` | cashbook | Cheque issued, not yet presented | Timing difference |
| `DEPOSIT_IN_TRANSIT` | cashbook | Deposit recorded, not yet credited | Timing difference |

## Scoring rules for the matching engine (week 3)

- A suggested pair is **correct** if the bank row and one of the cashbook rows in `cashbook_rows` appear
  together in `expected_matches.csv`.
- **Duplicate posting:** `cashbook_rows` lists both copies (`"128|129"`). Matching either copy is
  correct; the other copy must stay unmatched.
- **Amount mismatch:** the rows describe the same real payment, but an exact-amount engine must **not**
  match them. Matching them counts as a false positive. They are exceptions to investigate, not matches.
- `ambiguous_candidates` counts other cashbook rows with the same amount within ±5 days of the bank
  date. Pairs with a non-zero count cannot be resolved on amount and date alone. Report accuracy on this
  subset separately.

## Reference figures (seed 42)

| | Count |
|---|---|
| Bank rows / cashbook rows | 4,990 / 4,902 |
| Expected matches | 4,523 (219 ambiguous) |
| Bank exceptions | 467 |
| Cashbook exceptions | 379 |

## Supporting documents (RAG evidence)

```bash
python3 tools/datagen/docgen.py                    # after datagen.py; checks the CSV hashes first
set -a; . ./.env; set +a
python3 tools/datagen/load_documents.py            # upload through the API as admin@demo.test
python3 tools/datagen/load_documents.py --email admin@other.test \
    --files datasets/supporting-documents/canary/*.md --type Policy
cd ai-service && uv run python scripts/retrieval_smoke.py --report ../docs/evaluation/retrieval-smoke.md
```

| Kind | Count | Tied to |
|---|---|---|
| Policies (4 English, 1 Malay) | 5 | — |
| Remittance advice | 13 | 7 amount-mismatch receipts (states the true amount) and 6 bank credits without an invoice number |
| Official receipts from suppliers | 3 | amount-mismatch payments |
| Bank debit/credit advices | 7 | 4 bank charges and 3 unidentified credits (names the remitter) |
| Historical cases (June 2026) | 4 | — |

- `manifest.csv` lists each file with its event id and bank/cashbook row numbers.
- `retrieval_queries.csv` holds 38 questions (35 English, 3 Malay), each with the file that should
  answer it.
- `canary/` holds one document for the other organisation, used to prove that search never crosses
  tenants.
- Tests (`tools/datagen/test_docgen.py`) check that every linked document quotes its bank row's amount
  and date. For amount mismatches, the document must state the bank amount, never the wrongly keyed
  cashbook amount.

