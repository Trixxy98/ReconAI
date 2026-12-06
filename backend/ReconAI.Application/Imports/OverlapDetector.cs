using System.Text.RegularExpressions;
using ReconAI.Application.Normalization;

namespace ReconAI.Application.Imports;

/// <summary>
/// Finds rows that are already in the account (overlapping statements) and identical rows within a file.
/// Uses multiset counting: if the account holds one "SERVICE CHG 10.00" on a date and the new file has two,
/// only one is an overlap; the other is new.
/// </summary>
public static partial class OverlapDetector
{
    public const int MaxWarnings = 100;

    /// <summary>What makes two rows "the same transaction" for import purposes.</summary>
    public sealed record Fingerprint(DateOnly Date, decimal Amount, string Description, string? Reference);

    public sealed record ExistingRow(Guid Id, DateOnly Date, decimal Amount, string Description, string? NormalizedReference);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    public static Fingerprint Of(DateOnly date, decimal amount, string description, string? normalizedReference) =>
        new(date, amount, Whitespace().Replace(description.Trim().ToUpperInvariant(), " "), normalizedReference);

    public static Fingerprint Of(ParsedTransaction p) =>
        Of(p.Date, p.Amount, p.Description, TextNormalizer.NormalizeReference(p.Reference, p.Description));

    public static (IReadOnlyList<ParsedTransaction> Fresh, IReadOnlyList<OverlappingRow> Overlaps) Split(
        IReadOnlyList<ParsedTransaction> parsed, IEnumerable<ExistingRow> existing)
    {
        var pool = existing
            .GroupBy(e => Of(e.Date, e.Amount, e.Description, e.NormalizedReference))
            .ToDictionary(g => g.Key, g => new Queue<Guid>(g.Select(e => e.Id)));

        var fresh = new List<ParsedTransaction>(parsed.Count);
        var overlaps = new List<OverlappingRow>();
        foreach (var p in parsed)
        {
            if (pool.TryGetValue(Of(p), out var ids) && ids.Count > 0)
                overlaps.Add(new OverlappingRow(p.RowNumber, p.Date, p.Amount, p.Description, ids.Dequeue()));
            else
                fresh.Add(p);
        }
        return (fresh, overlaps);
    }

    /// <summary>Identical rows inside one file. Often a duplicate posting, sometimes legitimate; a human decides.</summary>
    public static IReadOnlyList<ImportWarning> DuplicatesWithinFile(IReadOnlyList<ParsedTransaction> parsed) =>
        parsed.GroupBy(Of)
            .Where(g => g.Count() > 1)
            .Select(g =>
            {
                var rows = g.Select(p => p.RowNumber).ToList();
                return new ImportWarning("DUPLICATE_ROWS",
                    $"Rows {string.Join(", ", rows)} are identical ({g.Key.Date:yyyy-MM-dd}, {g.Key.Amount:0.00}, '{g.First().Description}'). Possible duplicate posting.",
                    rows);
            })
            .Take(MaxWarnings)
            .ToList();
}
