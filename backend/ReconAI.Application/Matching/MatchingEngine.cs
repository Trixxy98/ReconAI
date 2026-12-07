using ReconAI.Application.Normalization;

namespace ReconAI.Application.Matching;

/// <summary>Proposal section 12. Every rule requires the exact amount.</summary>
public enum MatchRule
{
    /// <summary>Exact amount + exact (normalised) reference.</summary>
    ExactReference = 1,
    /// <summary>Exact amount + exact date.</summary>
    ExactDate = 2,
    /// <summary>Exact amount + similar normalised description, within the date tolerance.</summary>
    SimilarDescription = 3,
    /// <summary>Exact amount + date within the configured tolerance.</summary>
    DateTolerance = 4,
    /// <summary>Similar reference + exact amount + date within tolerance.</summary>
    SimilarReference = 5,
}

public sealed record MatchingOptions
{
    /// <summary>Max days between bank and cashbook dates for rules 3, 4 and 5 (either direction).</summary>
    public int DateToleranceDays { get; init; } = 7;

    /// <summary>Rule 1 still needs the dates to be plausibly related: a reused invoice number months apart is not a match.</summary>
    public int ReferenceWindowDays { get; init; } = 31;

    /// <summary>Minimum <see cref="TextNormalizer.Similarity"/> for rule 3.</summary>
    public decimal DescriptionThreshold { get; init; } = 0.5m;

    /// <summary>A free competing candidate within this score margin makes a proposal ambiguous.</summary>
    public decimal AmbiguityMargin { get; init; } = 0.02m;

    public static MatchingOptions Default { get; } = new();
}

/// <summary>The fields matching uses. Amounts are signed (+ in, − out) on both sides.</summary>
public sealed record MatchInput(Guid Id, DateOnly Date, decimal Amount, string? NormalizedDescription, string? NormalizedReference);

/// <summary>Why a pair was proposed; shown to the reviewer as evidence.</summary>
public sealed record MatchFeatures(
    int DateDiffDays, bool ReferenceEqual, bool ReferenceSimilar, bool ReferenceConflict, decimal DescriptionSimilarity);

public sealed record MatchProposal(
    Guid BankTransactionId,
    Guid CashbookTransactionId,
    MatchRule Rule,
    decimal Score,
    MatchFeatures Features,
    /// <summary>Another free candidate scored within the ambiguity margin: the choice between them is a guess.</summary>
    bool Ambiguous,
    int CompetingCandidates);

public sealed record MatchingResult(
    IReadOnlyList<MatchProposal> Proposals, IReadOnlyList<Guid> UnmatchedBank, IReadOnlyList<Guid> UnmatchedCashbook);

/// <summary>
/// Deterministic one-to-one matcher. It only <i>proposes</i>: every proposal needs a human decision.
/// Same input and options always give the same output (ties break on input order).
/// </summary>
public static class MatchingEngine
{
    /// <summary>Bump when rules or weights change; stored on every run.</summary>
    public const int Version = 1;

    // Score weights. Max total = 1.00. Kept as named constants so the reviewer-facing explanation and
    // the documentation can state exactly how a score was built.
    public const decimal AmountWeight = 0.50m;
    public const decimal ReferenceEqualWeight = 0.30m;
    public const decimal ReferenceSimilarWeight = 0.15m;
    public const decimal ReferenceConflictPenalty = 0.15m;
    public const decimal DateWeight = 0.15m;
    public const decimal DescriptionWeight = 0.05m;

    private sealed record Candidate(int Bank, int Cashbook, MatchRule Rule, decimal Score, MatchFeatures Features);

    public static MatchingResult Match(
        IReadOnlyList<MatchInput> bank, IReadOnlyList<MatchInput> cashbook, MatchingOptions? options = null)
    {
        var o = options ?? MatchingOptions.Default;

        // Every rule needs the exact amount, so candidates come from an amount index, not a full cross join.
        var byAmount = new Dictionary<decimal, List<int>>();
        for (var c = 0; c < cashbook.Count; c++)
        {
            if (!byAmount.TryGetValue(cashbook[c].Amount, out var list)) byAmount[cashbook[c].Amount] = list = [];
            list.Add(c);
        }

        var candidates = new List<Candidate>();
        for (var b = 0; b < bank.Count; b++)
        {
            if (!byAmount.TryGetValue(bank[b].Amount, out var sameAmount)) continue;
            foreach (var c in sameAmount)
                if (Evaluate(bank[b], cashbook[c], o) is { } e)
                    candidates.Add(new Candidate(b, c, e.Rule, e.Score, e.Features));
        }

        // Greedy assignment, best score first. Deterministic tie-breaks: smaller date gap, then input order.
        candidates.Sort((x, y) =>
        {
            var r = y.Score.CompareTo(x.Score);
            if (r != 0) return r;
            r = Math.Abs(x.Features.DateDiffDays).CompareTo(Math.Abs(y.Features.DateDiffDays));
            if (r != 0) return r;
            r = x.Bank.CompareTo(y.Bank);
            return r != 0 ? r : x.Cashbook.CompareTo(y.Cashbook);
        });

        var perBank = candidates.ToLookup(x => x.Bank);
        var perCashbook = candidates.ToLookup(x => x.Cashbook);
        var bankUsed = new bool[bank.Count];
        var cashbookUsed = new bool[cashbook.Count];
        var proposals = new List<MatchProposal>();

        foreach (var x in candidates)
        {
            if (bankUsed[x.Bank] || cashbookUsed[x.Cashbook]) continue;

            var floor = x.Score - o.AmbiguityMargin;
            var competing =
                perBank[x.Bank].Count(y => y != x && !cashbookUsed[y.Cashbook] && y.Score >= floor) +
                perCashbook[x.Cashbook].Count(y => y != x && !bankUsed[y.Bank] && y.Score >= floor);

            bankUsed[x.Bank] = cashbookUsed[x.Cashbook] = true;
            proposals.Add(new MatchProposal(bank[x.Bank].Id, cashbook[x.Cashbook].Id, x.Rule, x.Score, x.Features,
                competing > 0, competing));
        }

        return new MatchingResult(
            proposals,
            bank.Where((_, i) => !bankUsed[i]).Select(t => t.Id).ToList(),
            cashbook.Where((_, i) => !cashbookUsed[i]).Select(t => t.Id).ToList());
    }

    /// <summary>Rule and score for one pair, or null when no rule applies. Public for explanations and tests.</summary>
    public static (MatchRule Rule, decimal Score, MatchFeatures Features)? Evaluate(
        MatchInput bank, MatchInput cashbook, MatchingOptions? options = null)
    {
        var o = options ?? MatchingOptions.Default;
        if (bank.Amount != cashbook.Amount) return null;

        var days = bank.Date.DayNumber - cashbook.Date.DayNumber;
        var gap = Math.Abs(days);
        var (br, cr) = (bank.NormalizedReference, cashbook.NormalizedReference);
        var refEqual = br is not null && br == cr;
        var refSimilar = !refEqual && ReferencesSimilar(br, cr);
        var refConflict = br is not null && cr is not null && !refEqual && !refSimilar;
        var desc = TextNormalizer.Similarity(bank.NormalizedDescription, cashbook.NormalizedDescription);

        MatchRule? rule =
            refEqual && gap <= o.ReferenceWindowDays ? MatchRule.ExactReference
            : gap == 0 ? MatchRule.ExactDate
            : gap > o.DateToleranceDays ? null
            : refSimilar ? MatchRule.SimilarReference
            : desc >= o.DescriptionThreshold ? MatchRule.SimilarDescription
            : MatchRule.DateTolerance;
        if (rule is null) return null;

        var dateScore = gap > o.DateToleranceDays ? 0m : 1m - gap / (decimal)(o.DateToleranceDays + 1);
        var score = AmountWeight
                    + (refEqual ? ReferenceEqualWeight : refSimilar ? ReferenceSimilarWeight : 0m)
                    - (refConflict ? ReferenceConflictPenalty : 0m)
                    + DateWeight * dateScore
                    + DescriptionWeight * desc;

        return (rule.Value, Math.Round(Math.Clamp(score, 0m, 1m), 4),
            new MatchFeatures(days, refEqual, refSimilar, refConflict, desc));
    }

    /// <summary>
    /// Normalised references that differ by one typo (same length, one character) or where one is a
    /// truncation of the other (bank fields are often cut short). Both must be at least 6 characters.
    /// </summary>
    public static bool ReferencesSimilar(string? a, string? b)
    {
        if (a is null || b is null || a == b) return false;
        if (a.Length < 6 || b.Length < 6) return false;
        if (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal)) return true;
        if (a.Length != b.Length) return false;
        var diff = 0;
        for (var i = 0; i < a.Length && diff <= 1; i++)
            if (a[i] != b[i]) diff++;
        return diff == 1;
    }
}
