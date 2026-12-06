# Normalisation

Code: `backend/ReconAI.Application/Normalization/TextNormalizer.cs` (version 1). Values are stored on
every imported transaction (`normalized_description`, `normalized_reference`) so the matching engine
can query them in SQL. **If the rules change, bump `TextNormalizer.Version` and re-normalise stored rows.**

## Description → counterparty

1. Uppercase; remove document numbers (`INV-2026-12465`, `PV/00071`, `DD201955`) and cheque numbers.
2. Split on anything that is not a letter or digit.
3. Drop: single letters (bank truncation debris), tokens containing digits (dates like `151026`),
   payment-channel and filler words (`IBG TRF DUITNOW FPX JOMPAY CR DR PAYMENT RECEIPT TO FROM …`),
   company-form suffixes (`SDN BHD BH BERHAD PLT LTD …`).

| Raw | Normalised |
|---|---|
| `TRF ABC ENTERPRISE 151026` | `ABC ENTERPRISE` |
| `PAYMENT - ABC ENT` | `ABC ENT` |
| `IBG CR XYZ TRADING SDN BH` | `XYZ TRADING` |
| `Receipt from Mawar Travel & Tours INV-2026-10001` | `MAWAR TRAVEL TOURS` |
| `CHQ DEP` | *(null: nothing identifying)* |

## Reference

Uppercase alphanumerics only (`INV-2026-12465` → `INV202612465`). If the reference column is blank, the
first document or cheque number found in the description is used.

## Similarity

`TextNormalizer.Similarity(a, b)`: Dice coefficient over tokens, 0–1. Two tokens match when equal or when
one is a prefix (≥ 3 letters) of the other, so `ENT`≈`ENTERPRISE` and `HARDWAR`≈`HARDWARE`.

## Measured on the synthetic dataset (seed 42)

From `NormalizationQualityTests`, which fails the build if quality drops:

| Measure | Value |
|---|---|
| True pairs with similarity ≥ 0.5 | 100% |
| Unrelated pairs with similarity ≥ 0.5 | 5.5% (28 counterparties ⇒ ~3.6% share one by chance) |
| Mean similarity, true / unrelated | 0.915 / 0.055 |
| Bank rows with no name left (`CHQ DEP`) | 605 of 4,523 matched pairs |
| Reference equal, raw → normalised | 68.7% → 73.6% |
| Blank cashbook references recovered from description | 221 of 221 |

Takeaway for the matching engine: a description identifies the **counterparty**, not the transaction.
Use it to support amount, date and reference, never as the only evidence.
