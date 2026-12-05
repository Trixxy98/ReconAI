using System.Globalization;
using System.Text.RegularExpressions;

namespace ReconAI.Application.Imports;

public static partial class AmountParser
{
    // 1234.56 | 1,234.56 | -1,234.56 ; at most two decimal places (MYR precision).
    [GeneratedRegex(@"^-?(\d{1,3}(,\d{3})+|\d+)(\.\d{1,2})?$")]
    private static partial Regex Pattern();

    public static bool TryParse(string? text, out decimal value)
    {
        value = 0;
        var t = text?.Trim();
        if (string.IsNullOrEmpty(t) || !Pattern().IsMatch(t)) return false;
        return decimal.TryParse(t.Replace(",", ""), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out value);
    }
}

/// <summary>
/// Finds the one date format that reads every value in a column. Never guesses: if two formats both
/// fit but give different dates (05/07/2026 = 5 July or 7 May), the column is ambiguous.
/// </summary>
public static class DateFormatDetector
{
    public static readonly string[] KnownFormats =
    [
        "dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd", "dd-MM-yyyy", "dd.MM.yyyy",
        "dd MMM yyyy", "d MMM yyyy", "dd-MMM-yyyy", "MM/dd/yyyy", "M/d/yyyy",
    ];

    public sealed record Detection(string? Format, string? Error);

    public static Detection Detect(IEnumerable<string> values)
    {
        var sample = values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();
        if (sample.Count == 0) return new Detection(null, "The date column is empty.");

        // Best fit = the format(s) that read the most values. A few bad cells must not hide the format;
        // they are reported row by row by the parser instead.
        var scored = KnownFormats
            .Select(f => (Format: f, Dates: sample.Select(v => Parse(v, f)).ToList()))
            .Select(x => (x.Format, x.Dates, Count: x.Dates.Count(d => d is not null)))
            .ToList();
        var best = scored.Max(x => x.Count);
        if (best == 0)
            return new Detection(null, $"Dates are not in a recognised format (e.g. '{sample[0]}'). Set DateFormat explicitly.");

        var fitting = scored.Where(x => x.Count == best).ToList();
        var first = fitting[0];
        var conflicting = fitting.FirstOrDefault(x => !x.Dates.SequenceEqual(first.Dates));
        if (conflicting.Format is not null)
            return new Detection(null,
                $"Dates are ambiguous: both '{first.Format}' and '{conflicting.Format}' fit but give different dates. Set DateFormat explicitly.");

        return new Detection(first.Format, null);
    }

    public static DateOnly? Parse(string value, string format) =>
        DateOnly.TryParseExact(value.Trim(), format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
