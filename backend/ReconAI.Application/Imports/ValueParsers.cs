using System.Globalization;
using System.Text.RegularExpressions;

namespace ReconAI.Application.Imports;

/// <summary>How a sign was written: DR/CR suffix, or a minus/brackets.</summary>
public enum AmountMarker { None, Debit, Credit, Negative }

/// <summary>
/// Strict money parser, max 2 decimals (MYR). Accepts the forms banks actually print:
/// 1,234.56 · -1234.56 · 1234.56- · (1,234.56) · RM1,234.56 · MYR 1234.56 · 1,234.56 DR · 1,234.56 CR.
/// DR and minus/brackets mean money out (negative); CR means money in. Contradictions ("-100 CR") fail.
/// </summary>
public static partial class AmountParser
{
    [GeneratedRegex(@"^(\d{1,3}(,\d{3})+|\d+)(\.\d{1,2})?$")]
    private static partial Regex Core();

    [GeneratedRegex(@"\s*(DR|CR)$")]
    private static partial Regex SideSuffix();

    [GeneratedRegex(@"^(RM|MYR)\s*|\s*(RM|MYR)$")]
    private static partial Regex Currency();

    public static bool TryParse(string? text, out decimal value) => TryParse(text, out value, out _);

    public static bool TryParse(string? text, out decimal value, out AmountMarker marker)
    {
        value = 0;
        marker = AmountMarker.None;
        var t = text?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(t)) return false;

        var side = SideSuffix().Match(t);
        if (side.Success)
        {
            marker = side.Groups[1].Value == "DR" ? AmountMarker.Debit : AmountMarker.Credit;
            t = t[..side.Index];
        }

        var negations = 0;
        if (t.StartsWith('-')) { negations++; t = t[1..].TrimStart(); }                       // "-RM100"
        t = Currency().Replace(t, "");
        if (t.StartsWith('(') && t.EndsWith(')')) { negations++; t = Currency().Replace(t[1..^1].Trim(), ""); } // "(RM100)"
        if (t.StartsWith('-')) { negations++; t = t[1..]; }                                   // "RM-100"
        if (t.EndsWith('-')) { negations++; t = t[..^1]; }                                    // "100-"

        if (negations > 1 || !Core().IsMatch(t)) return false; // "--100", "(-100)", …
        var negative = negations == 1;
        if (negative && marker != AmountMarker.None) return false; // "-100 CR", "(100) DR": ambiguous
        if (!decimal.TryParse(t.Replace(",", ""), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var magnitude))
            return false;

        if (negative) marker = AmountMarker.Negative;
        value = marker is AmountMarker.Debit or AmountMarker.Negative ? -magnitude : magnitude;
        return true;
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
