using System.Text.RegularExpressions;
using ReconAI.Domain.Enums;

namespace ReconAI.Application.Reconciliation;

public sealed record ExceptionOptions
{
    /// <summary>Max days between the two sides for an amount-mismatch counterpart.</summary>
    public int CounterpartToleranceDays { get; init; } = 7;

    /// <summary>Receipts this close to period end are treated as deposits in transit.</summary>
    public int CutoffDays { get; init; } = 7;

    /// <summary>Bank debits above this are not treated as fees, whatever the wording.</summary>
    public decimal MaxBankChargeAmount { get; init; } = 500m;

    public static ExceptionOptions Default { get; } = new();
}

/// <summary>A transaction as the classifier sees it. Taken = confirmed anywhere or suggested in this run.</summary>
public sealed record ClassifierTx(
    Guid Id, DateOnly Date, decimal Amount, string Description, string? NormalizedDescription, string? NormalizedReference,
    bool Taken);

public sealed record ClassifiedException(
    TransactionSource Side, Guid TransactionId, ExceptionType Type, string Reason,
    Guid? CounterpartId = null, decimal? AmountDifference = null);

/// <summary>
/// Explains unmatched transactions with deterministic, structural rules: direction of money, amount size,
/// cheque numbers, distance to period end and counterpart references. It never reads exception labels that
/// may appear in descriptions (e.g. "Deposit in transit"), so it behaves the same on real data.
/// The label is a starting point for investigation, not a conclusion.
/// </summary>
public static partial class ExceptionClassifier
{
    // Words banks print on fee lines. Matched as whole words on the raw description.
    private static readonly HashSet<string> FeeWords =
    [
        "CHARGE", "CHARGES", "CHG", "CHGS", "FEE", "FEES", "DUTY", "COMMISSION", "COMM", "MAINTENANCE",
        "PENALTY", "LEVY", "SST", "GST", "HANDLING",
    ];

    [GeneratedRegex(@"^CHQ\d{6,}$")]
    private static partial Regex ChequeReference();

    [GeneratedRegex(@"[A-Z]+")]
    private static partial Regex Words();

    public static IReadOnlyList<ClassifiedException> Classify(
        IReadOnlyList<ClassifierTx> bank, IReadOnlyList<ClassifierTx> cashbook, DateOnly periodStart, DateOnly periodEnd,
        ExceptionOptions? options = null)
    {
        var o = options ?? ExceptionOptions.Default;
        bool InPeriod(ClassifierTx t) => t.Date >= periodStart && t.Date <= periodEnd;

        var openBank = bank.Where(t => !t.Taken).ToList();
        var openCash = cashbook.Where(t => !t.Taken).ToList();
        var result = new List<ClassifiedException>();

        foreach (var t in openBank.Where(InPeriod))
            result.Add(MismatchOf(t, openCash, TransactionSource.Bank, o) ?? ClassifyBankOnly(t, o));

        var duplicates = DuplicatePostings(cashbook);
        foreach (var t in openCash.Where(InPeriod))
            result.Add(duplicates.TryGetValue(t.Id, out var twin)
                ? new ClassifiedException(TransactionSource.Cashbook, t.Id, ExceptionType.DuplicatePosting,
                    "Identical to another cashbook entry (date, amount, reference, description) that is already matched.",
                    twin)
                : MismatchOf(t, openBank, TransactionSource.Cashbook, o) ?? ClassifyCashbookOnly(t, periodEnd, o));

        return result;
    }

    /// <summary>Same reference and direction on the other side, close in date, different amount.</summary>
    private static ClassifiedException? MismatchOf(
        ClassifierTx t, IReadOnlyList<ClassifierTx> otherSide, TransactionSource side, ExceptionOptions o)
    {
        if (t.NormalizedReference is null) return null;
        var other = otherSide
            .Where(x => x.NormalizedReference == t.NormalizedReference && x.Amount != t.Amount
                        && Math.Sign(x.Amount) == Math.Sign(t.Amount)
                        && Math.Abs(x.Date.DayNumber - t.Date.DayNumber) <= o.CounterpartToleranceDays)
            .OrderBy(x => Math.Abs(x.Amount - t.Amount)).ThenBy(x => Math.Abs(x.Date.DayNumber - t.Date.DayNumber))
            .FirstOrDefault();
        if (other is null) return null;

        var diff = t.Amount - other.Amount;
        var otherName = side == TransactionSource.Bank ? "cashbook" : "bank";
        return new ClassifiedException(side, t.Id, ExceptionType.AmountMismatch,
            $"The {otherName} has reference {t.NormalizedReference} for {Math.Abs(other.Amount):0.00} on {other.Date:yyyy-MM-dd}; " +
            $"this entry is {Math.Abs(t.Amount):0.00} (difference {Math.Abs(diff):0.00}).",
            other.Id, diff);
    }

    private static ClassifiedException ClassifyBankOnly(ClassifierTx t, ExceptionOptions o)
    {
        var words = Words().Matches(t.Description.ToUpperInvariant()).Select(m => m.Value);
        if (t.Amount < 0 && -t.Amount <= o.MaxBankChargeAmount && words.Any(FeeWords.Contains))
            return new ClassifiedException(TransactionSource.Bank, t.Id, ExceptionType.BankCharge,
                $"Small bank debit ({-t.Amount:0.00}) worded as a fee; usually needs a cashbook adjustment.");

        return new ClassifiedException(TransactionSource.Bank, t.Id, ExceptionType.MissingLedgerEntry,
            t.Amount < 0
                ? "Money left the bank with no cashbook payment (e.g. direct debit or standing order)."
                : "Money arrived in the bank with no cashbook receipt (e.g. interest or an unrecorded customer payment).");
    }

    private static ClassifiedException ClassifyCashbookOnly(ClassifierTx t, DateOnly periodEnd, ExceptionOptions o)
    {
        var daysToEnd = periodEnd.DayNumber - t.Date.DayNumber;
        if (t.Amount < 0 && t.NormalizedReference is { } r && ChequeReference().IsMatch(r))
            return new ClassifiedException(TransactionSource.Cashbook, t.Id, ExceptionType.OutstandingCheque,
                $"Cheque {r[3..]} issued {daysToEnd} day(s) before period end and not yet presented.");

        if (t.Amount > 0 && daysToEnd <= o.CutoffDays)
            return new ClassifiedException(TransactionSource.Cashbook, t.Id, ExceptionType.DepositInTransit,
                $"Receipt booked {daysToEnd} day(s) before period end; the bank has probably not credited it yet.");

        return new ClassifiedException(TransactionSource.Cashbook, t.Id, ExceptionType.Unexplained,
            "Recorded in the cashbook but not found in the bank, and no rule explains why.");
    }

    /// <summary>Open cashbook rows identical to a row that is taken (or, if none is, to an earlier open row).</summary>
    private static Dictionary<Guid, Guid> DuplicatePostings(IReadOnlyList<ClassifierTx> cashbook)
    {
        var map = new Dictionary<Guid, Guid>();
        foreach (var g in cashbook.GroupBy(t => (t.Date, t.Amount, t.NormalizedReference, t.NormalizedDescription)))
        {
            if (g.Count() < 2) continue;
            var keep = g.FirstOrDefault(t => t.Taken) ?? g.First();
            foreach (var t in g)
                if (t != keep && !t.Taken) map[t.Id] = keep.Id;
        }
        return map;
    }
}
