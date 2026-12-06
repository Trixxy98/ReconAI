using System.Text.RegularExpressions;

namespace ReconAI.Application.Normalization;

/// <summary>
/// Turns free-text descriptions and references into comparable forms for deterministic matching.
/// Pure and culture-invariant. If the rules change, bump <see cref="Version"/> and re-normalise
/// stored transactions, because matching compares stored values.
/// </summary>
public static partial class TextNormalizer
{
    public const int Version = 1;

    /// <summary>Payment-channel and filler words that say nothing about the counterparty.</summary>
    private static readonly HashSet<string> NoiseWords =
    [
        "IBG", "IBFT", "GIRO", "INSTANT", "ONLINE", "DUITNOW", "FPX", "JOMPAY", "TRF", "TRANSFER", "TT",
        "CR", "DR", "PAYMENT", "PAYMT", "PYMT", "PMT", "PAY", "RCPT", "RECEIPT", "RECEIVED", "INV", "INVOICE",
        "REF", "CHQ", "CHEQUE", "DEP", "DEPOSIT", "TRANSIT", "TO", "FROM", "IN", "OF", "FOR", "THE", "AND", "BY",
    ];

    /// <summary>Company-form suffixes (Malaysian and common English), including bank-truncated forms.</summary>
    private static readonly HashSet<string> LegalSuffixes =
        ["SDN", "BHD", "BH", "BERHAD", "PLT", "CO", "LTD", "LIMITED", "INC", "CORP", "CORPORATION"];

    // Document numbers bookkeepers type into descriptions: INV-2026-12465, PV/00071, OR 123, DD201955 …
    [GeneratedRegex(@"\b(?:INV|BILL|PO|DO|CN|DN|OR|PV|RV|JV|DD)[-/ ]?\d[\d/-]*\d\b", RegexOptions.IgnoreCase)]
    private static partial Regex DocumentNumber();

    // Cheque numbers: "CHQ 300001", "Cheque 300001", "CHEQUE NO. 300001", "CHQ300001"
    [GeneratedRegex(@"\b(?:CHQ|CHEQUE)\s*(?:NO\.?\s*)?(\d{6,})\b", RegexOptions.IgnoreCase)]
    private static partial Regex ChequeNumber();

    [GeneratedRegex(@"[^A-Z0-9]+")]
    private static partial Regex NonAlphanumeric();

    /// <summary>
    /// "TRF ABC ENTERPRISE 151026" → "ABC ENTERPRISE";
    /// "Payment to XYZ Trading Sdn Bhd INV-2026-12465" → "XYZ TRADING".
    /// Returns null when nothing identifying is left (e.g. "CHQ DEP").
    /// </summary>
    public static string? NormalizeDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return null;

        var text = description.ToUpperInvariant();
        text = DocumentNumber().Replace(text, " ");
        text = ChequeNumber().Replace(text, " ");

        var tokens = NonAlphanumeric().Split(text)
            .Where(t => t.Length > 1)                 // lone letters are usually truncation debris ("CATERING S")
            .Where(t => !t.Any(char.IsDigit))         // dates (151026), counters, stray numbers
            .Where(t => !NoiseWords.Contains(t) && !LegalSuffixes.Contains(t))
            .ToList();

        return tokens.Count == 0 ? null : string.Join(' ', tokens);
    }

    /// <summary>
    /// Uppercase alphanumerics only: "INV-2026-12465" → "INV202612465". When the reference is blank,
    /// falls back to a document or cheque number found in the description.
    /// </summary>
    public static string? NormalizeReference(string? reference, string? description = null)
    {
        var source = string.IsNullOrWhiteSpace(reference) ? ExtractReference(description) : reference;
        if (string.IsNullOrWhiteSpace(source)) return null;
        var normalized = NonAlphanumeric().Replace(source.ToUpperInvariant(), "");
        return normalized.Length == 0 ? null : normalized;
    }

    public static string? ExtractReference(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return null;
        var doc = DocumentNumber().Match(description);
        if (doc.Success) return doc.Value;
        var chq = ChequeNumber().Match(description);
        return chq.Success ? "CHQ" + chq.Groups[1].Value : null;
    }

    /// <summary>
    /// Dice similarity over tokens of two normalised descriptions, 0–1. Tokens match when equal or when
    /// one is a prefix of the other (≥3 chars), which covers abbreviations (ENT/ENTERPRISE) and bank
    /// truncation (HARDWAR/HARDWARE). Each token is used at most once.
    /// </summary>
    public static decimal Similarity(string? normalizedA, string? normalizedB)
    {
        if (string.IsNullOrEmpty(normalizedA) || string.IsNullOrEmpty(normalizedB)) return 0m;
        var a = normalizedA.Split(' ');
        var b = normalizedB.Split(' ').ToList();

        var matches = 0;
        foreach (var token in a)
        {
            var i = b.FindIndex(t => TokensMatch(token, t));
            if (i < 0) continue;
            matches++;
            b.RemoveAt(i);
        }
        return Math.Round(2m * matches / (a.Length + normalizedB.Split(' ').Length), 4);
    }

    private static bool TokensMatch(string x, string y)
    {
        if (x == y) return true;
        var (shorter, longer) = x.Length <= y.Length ? (x, y) : (y, x);
        return shorter.Length >= 3 && longer.StartsWith(shorter, StringComparison.Ordinal);
    }
}
