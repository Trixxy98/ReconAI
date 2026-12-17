using ReconAI.Application.Matching;
using ReconAI.Application.Normalization;

namespace ReconAI.Application.Investigations;

public sealed record CandidateOptions
{
    /// <summary>Cashbook records further than this from the bank date are not candidates.</summary>
    public int WindowDays { get; init; } = 14;
    public int MaxCandidates { get; init; } = 5;
    /// <summary>Minimum description similarity (0–1) for a name-only candidate.</summary>
    public decimal NameSimilarityMin { get; init; } = 0.3m;

    public static CandidateOptions Default { get; } = new();
}

public sealed record CandidateInput(
    Guid Id, DateOnly Date, decimal Amount, string Description, string? NormalizedDescription, string? NormalizedReference);

/// <summary>
/// Facts about one cashbook record compared with the bank transaction. Every value is computed here, in
/// decimal; the AI may cite these facts but never computes its own.
/// </summary>
public sealed record CandidateFacts(
    Guid CashbookTransactionId,
    decimal AmountDifference,
    int DateDifferenceDays,
    bool AmountEqual,
    bool DigitsTransposed,
    bool ReferenceEqual,
    bool ReferenceSimilar,
    decimal NameSimilarity,
    IReadOnlyList<string> Signals);

/// <summary>
/// Finds cashbook records that could explain an unmatched bank transaction, for a person to review.
/// Wider than the matching engine on purpose: it also proposes records whose amount differs (keying errors)
/// and records the engine left alone. A candidate is a lead, never a match.
/// </summary>
public static class CandidateFinder
{
    public static IReadOnlyList<CandidateFacts> Find(
        CandidateInput bank, IEnumerable<CandidateInput> cashbook, CandidateOptions? options = null)
    {
        var o = options ?? CandidateOptions.Default;
        return cashbook
            .Where(c => Math.Sign(c.Amount) == Math.Sign(bank.Amount))
            .Where(c => Math.Abs(c.Date.DayNumber - bank.Date.DayNumber) <= o.WindowDays)
            .Select(c => Compare(bank, c))
            .Where(f => f.AmountEqual || f.DigitsTransposed || f.ReferenceEqual || f.ReferenceSimilar
                        || f.NameSimilarity >= o.NameSimilarityMin)
            .OrderByDescending(f => f.AmountEqual)
            .ThenByDescending(f => f.ReferenceEqual || f.ReferenceSimilar)
            .ThenByDescending(f => f.DigitsTransposed)
            .ThenByDescending(f => f.NameSimilarity)
            .ThenBy(f => Math.Abs(f.DateDifferenceDays))
            .ThenBy(f => f.CashbookTransactionId)
            .Take(o.MaxCandidates)
            .ToList();
    }

    public static CandidateFacts Compare(CandidateInput bank, CandidateInput cashbook)
    {
        var diff = cashbook.Amount - bank.Amount;
        var days = cashbook.Date.DayNumber - bank.Date.DayNumber;
        var refEqual = bank.NormalizedReference is not null && bank.NormalizedReference == cashbook.NormalizedReference;
        var refSimilar = !refEqual && MatchingEngine.ReferencesSimilar(bank.NormalizedReference, cashbook.NormalizedReference);
        var name = TextNormalizer.Similarity(bank.NormalizedDescription, cashbook.NormalizedDescription);
        var transposed = diff != 0 && DigitsTransposed(bank.Amount, cashbook.Amount);

        var signals = new List<string>();
        if (diff == 0) signals.Add("amount_equal");
        if (transposed) signals.Add("amount_digits_transposed");
        if (refEqual) signals.Add("reference_equal");
        if (refSimilar) signals.Add("reference_similar");
        if (name >= CandidateOptions.Default.NameSimilarityMin) signals.Add("name_similar");
        if (days == 0) signals.Add("same_date");
        return new CandidateFacts(cashbook.Id, diff, days, diff == 0, transposed, refEqual, refSimilar, name, signals);
    }

    /// <summary>
    /// Same digits in a different order, e.g. 1,734.85 and 1,743.85 (the difference then divides by 9,
    /// the classic transposition check in policy POL-04).
    /// </summary>
    public static bool DigitsTransposed(decimal a, decimal b)
    {
        string Digits(decimal x) => Math.Abs(x).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture).Replace(".", "");
        var (da, db) = (Digits(a), Digits(b));
        if (da == db || da.Length != db.Length) return false;
        var diffCents = Math.Abs((long)Math.Round((a - b) * 100m));
        return diffCents % 9 == 0 && da.OrderBy(c => c).SequenceEqual(db.OrderBy(c => c));
    }
}
