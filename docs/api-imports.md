# Import API

Both endpoints take `multipart/form-data` and need the **Finance Officer** role. Max file size 10 MB,
max 50,000 rows. Formats: `.csv` (UTF-8, delimiter auto-detected) and `.xlsx` (first worksheet,
headers on the first used row).

| Method | Path | Purpose |
|---|---|---|
| POST | `/api/v1/imports/bank-statement` | Import a bank statement |
| POST | `/api/v1/imports/cashbook` | Import cashbook records |
| GET | `/api/v1/imports?bankAccountId=` | List import batches (any role) |

Form fields: `file`, `bankAccountId`, optional `mapping` (JSON).

```bash
curl -X POST http://localhost:5080/api/v1/imports/bank-statement \
  -H "Authorization: Bearer $TOKEN" \
  -F bankAccountId=<id> \
  -F file=@datasets/bank-statements/synthetic_bank_statement.csv
```

## Column mapping

Unset fields are auto-detected from common header names (case-insensitive):

| Field | Recognised headers |
|---|---|
| `date` | Date, Transaction Date, Txn Date, Posting Date, Value Date |
| `description` | Description, Particulars, Narration, Details |
| `reference` | Reference, Ref, Ref No, Reference No, Cheque No |
| `moneyIn` | Credit, Deposit(s), Receipt(s), Money In, CR |
| `moneyOut` | Debit, Withdrawal(s), Payment(s), Money Out, DR |
| `amount` | Amount, Transaction Amount (one signed column: + in, − out) |
| `balance` | Balance, Running Balance (optional; enables the running-balance check) |
| `voucherNo` | Voucher No, Voucher, Document No (cashbook) |

Example override: `{"dateFormat":"dd/MM/yyyy","moneyIn":"Deposits","moneyOut":"Withdrawals"}`

## Validation (all or nothing)

If any row fails, **nothing is imported** and the response lists every problem (first 100).

- **Date format** is detected for the whole column. If two formats fit but give different dates
  (`05/07/2026`), the file is rejected until `dateFormat` is set. The system never guesses.
- **Amounts:** max 2 decimals. Accepted forms: `1,234.56`, `-1234.56`, `1234.56-`, `(1,234.56)`,
  `RM1,234.56`, `MYR 1234.56`, `1,234.56 DR` (out), `1,234.56 CR` (in). Contradictions such as `-100 CR`
  are rejected. In split columns a DR/CR marker must agree with the column (`100 CR` in *Debit* fails).
  Exactly one of money-in/money-out per row. Zero is rejected.
- **Normalisation:** each row also stores a normalised description and reference; see
  [`normalization.md`](normalization.md).
- **Running balance:** when a balance column exists, `balance[n] = balance[n-1] + amount[n]` must hold.
  A break means a missing or altered row.
- **Same file twice** into the same account and source → `409` with `existingBatchId`.
- Blank rows are skipped but still counted, so row numbers in errors match the file.

## Responses

| Status | When |
|---|---|
| 201 | Imported: batch id, row count, period, totals in/out, mapping used |
| 404 | Bank account not found (or belongs to another organisation) |
| 409 | This exact file was already imported |
| 415 | Not .csv/.xlsx, or unreadable |
| 422 | Rejected: `errors[]` with `row`, `column`, `message`; nothing was saved |
