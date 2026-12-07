using ReconAI.Application.Reconciliation;
using ReconAI.Domain.Enums;

namespace ReconAI.Tests.Reconciliation;

public class ExceptionClassifierTests
{
    private static readonly DateOnly Start = new(2026, 12, 1);
    private static readonly DateOnly End = new(2026, 12, 31);

    private static ClassifierTx Tx(int day, decimal amount, string description, string? reference = null, bool taken = false, string? norm = null) =>
        new(Guid.NewGuid(), new DateOnly(2026, 12, day), amount, description, norm, reference, taken);

    private static ExceptionType TypeOf(ClassifierTx t, IReadOnlyList<ClassifierTx>? bank = null, IReadOnlyList<ClassifierTx>? cash = null) =>
        ExceptionClassifier.Classify(bank ?? [], cash ?? [], Start, End).Single(c => c.TransactionId == t.Id).Type;

    [Theory]
    [InlineData(-10.00, "SERVICE CHG", ExceptionType.BankCharge)]
    [InlineData(-0.10, "IBG CHARGES", ExceptionType.BankCharge)]
    [InlineData(-5000.00, "LATE PAYMENT FEE", ExceptionType.MissingLedgerEntry)] // too large to assume a fee
    [InlineData(10.00, "FEE REVERSAL", ExceptionType.MissingLedgerEntry)]        // money in is never a charge
    [InlineData(-120.00, "DIRECT DEBIT TNB", ExceptionType.MissingLedgerEntry)]
    [InlineData(160.54, "INTEREST CR", ExceptionType.MissingLedgerEntry)]
    [InlineData(-10.00, "COFFEE SUPPLIES", ExceptionType.MissingLedgerEntry)]    // whole words only
    public void Bank_only_entries(double amount, string description, ExceptionType expected)
    {
        var t = Tx(10, (decimal)amount, description);
        Assert.Equal(expected, TypeOf(t, bank: [t]));
    }

    [Fact]
    public void Cashbook_only_entries_use_structure_not_wording()
    {
        var cheque = Tx(5, -900m, "Payment to Acme", "CHQ300123");
        var lateReceipt = Tx(28, 500m, "Receipt from Acme");
        var earlyReceipt = Tx(5, 500m, "Deposit in transit - Acme"); // the words alone prove nothing
        var transfer = Tx(29, -500m, "Payment to Acme", "INV202612345");
        var cash = new[] { cheque, lateReceipt, earlyReceipt, transfer };

        Assert.Equal(ExceptionType.OutstandingCheque, TypeOf(cheque, cash: cash));
        Assert.Equal(ExceptionType.DepositInTransit, TypeOf(lateReceipt, cash: cash));
        Assert.Equal(ExceptionType.Unexplained, TypeOf(earlyReceipt, cash: cash));
        Assert.Equal(ExceptionType.Unexplained, TypeOf(transfer, cash: cash));
    }

    [Fact]
    public void Amount_mismatch_needs_same_reference_direction_and_nearby_date()
    {
        var bank = Tx(10, -521.13m, "IBG DR GEMILANG", "INV202615155");
        var cash = Tx(10, -251.13m, "Payment to Gemilang", "INV202615155");
        var r = ExceptionClassifier.Classify([bank], [cash], Start, End);

        var b = r.Single(c => c.TransactionId == bank.Id);
        Assert.Equal(ExceptionType.AmountMismatch, b.Type);
        Assert.Equal(cash.Id, b.CounterpartId);
        Assert.Equal(-270.00m, b.AmountDifference);
        Assert.Equal(ExceptionType.AmountMismatch, r.Single(c => c.TransactionId == cash.Id).Type);

        var opposite = Tx(10, 251.13m, "Receipt", "INV202615155");
        Assert.Equal(ExceptionType.MissingLedgerEntry, TypeOf(bank, [bank], [opposite]));
        var early = Tx(1, -521.13m, "IBG DR", "INV202615155");
        var farAway = Tx(30, -251.13m, "Payment", "INV202615155"); // 29 days apart
        Assert.Equal(ExceptionType.MissingLedgerEntry, TypeOf(early, [early], [farAway]));
    }

    [Fact]
    public void Matched_counterparts_are_not_reused_for_mismatches()
    {
        var bank = Tx(10, -521.13m, "IBG DR", "INV202615155");
        var takenCash = Tx(10, -251.13m, "Payment", "INV202615155", taken: true);
        Assert.Equal(ExceptionType.MissingLedgerEntry, TypeOf(bank, [bank], [takenCash]));
    }

    [Fact]
    public void Duplicate_posting_points_at_the_matched_copy()
    {
        var matched = Tx(6, -6600m, "Payment to Kasturi", "INV202615796", taken: true, norm: "KASTURI");
        var copy = Tx(6, -6600m, "Payment to Kasturi", "INV202615796", norm: "KASTURI");
        var c = ExceptionClassifier.Classify([], [matched, copy], Start, End).Single();

        Assert.Equal(copy.Id, c.TransactionId);
        Assert.Equal(ExceptionType.DuplicatePosting, c.Type);
        Assert.Equal(matched.Id, c.CounterpartId);
    }

    [Fact]
    public void Two_open_identical_entries_leave_one_as_the_original()
    {
        var a = Tx(6, -100m, "Payment", "INV202600001");
        var b = Tx(6, -100m, "Payment", "INV202600001");
        var r = ExceptionClassifier.Classify([], [a, b], Start, End);
        Assert.Single(r, c => c.Type == ExceptionType.DuplicatePosting);
        Assert.Single(r, c => c.Type == ExceptionType.Unexplained);
    }

    [Fact]
    public void Only_transactions_inside_the_period_are_reported()
    {
        var before = new ClassifierTx(Guid.NewGuid(), new DateOnly(2026, 11, 28), -10m, "SERVICE CHG", null, null, false);
        Assert.Empty(ExceptionClassifier.Classify([before], [], Start, End));
    }
}
