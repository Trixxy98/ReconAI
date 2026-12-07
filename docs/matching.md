# Matching engine

Code: `backend/ReconAI.Application/Matching/MatchingEngine.cs`. Pure and deterministic: the same input and
options always give the same output. It only **proposes** matches; a person confirms or rejects every one.

## Rules (proposal section 12)

Every rule needs the **exact amount** (same sign). A pair is labelled with the first rule that applies:

| # | Rule | Condition |
|---|---|---|
| 1 | ExactReference | normalised references equal, dates within 31 days |
| 2 | ExactDate | same date |
| 5 | SimilarReference | references differ by one character or one is a truncation (≥ 6 chars), within tolerance |
| 3 | SimilarDescription | description similarity ≥ 0.5, within tolerance |
| 4 | DateTolerance | dates within tolerance (default 7 days, either direction) |

## Score (0–1)

| Feature | Points |
|---|---|
| Exact amount | 0.50 |
| Reference equal / similar | +0.30 / +0.15 |
| References present on both sides but different | −0.15 |
| Date closeness | +0.15 × (1 − gap ÷ (tolerance + 1)) |
| Description similarity | +0.05 × similarity |

## Assignment

One-to-one (the proposal's MVP constraint). Every candidate pair is sorted by score; ties go to the smaller
date gap, then input order. Pairs are taken greedily while both sides are free. A proposal is **ambiguous**
when another free candidate scored within 0.02 of it, so the choice between them is a guess. The reviewer
sees this flag.

## Evaluation (`MatchingEvaluationTests`)

Inputs are put in a fixed pseudo-random order (by row number). Tie-breaks then cannot line up with the
order the ground truth was generated in, and every run of the test gives the same numbers.

| Metric | Target | Full dataset | Bank references removed |
|---|---|---|---|
| Precision | ≥ 98% | 99.98% | 99.85% |
| Recall | ≥ 90% | 99.98% | 99.82% |
| False-positive rate | ≤ 2% | 0.02% | 0.15% |
| Unmatched-detection recall | ≥ 95% | 99.88% | 99.76% |
| Precision of non-ambiguous proposals | ≥ 99.9% | 100% | 100% |

Every wrong proposal so far was flagged ambiguous (same round amount, e.g. RM100.00, on nearby dates).

**Caveat.** The synthetic data is easier than real data. Amounts with cents rarely collide, and every
date-lag pair also shares a reference, so on the full dataset only rules 1 and 2 fire. The
"bank references removed" case is the one that exercises rules 3 and 4. Expect lower numbers on real
statements, where round amounts and recurring payments are common.
