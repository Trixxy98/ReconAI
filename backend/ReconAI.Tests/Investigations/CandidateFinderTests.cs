using ReconAI.Application.Investigations;
using ReconAI.Application.Normalization;

namespace ReconAI.Tests.Investigations;

public class CandidateFinderTests
{
    private static readonly DateOnly D = new(2026, 8, 10);

    private static CandidateInput Tx(decimal amount, string description, string? reference = null, int dayOffset = 0) =>
        new(Guid.NewGuid(), D.AddDays(dayOffset), amount, description, TextNormalizer.NormalizeDescription(description),
            TextNormalizer.NormalizeReference(reference, description));

    private static readonly CandidateInput Bank = Tx(1734.85m, "TRF ORKID MEDICAL SUPPLIES", "INV-2026-12522");

    [Fact]
    public void Exact_amount_comes_first_and_keying_errors_are_flagged_with_the_difference()
    {
        var exact = Tx(1734.85m, "Receipt from Seri Kemboja Trading", dayOffset: 3);
        var transposed = Tx(1743.85m, "Receipt from Orkid Medical Supplies INV-2026-12522", "INV-2026-12522", dayOffset: 1);

        var found = CandidateFinder.Find(Bank, [transposed, exact]);

        Assert.Equal([exact.Id, transposed.Id], found.Select(f => f.CashbookTransactionId));
        var t = found[1];
        Assert.Equal(9.00m, t.AmountDifference);
        Assert.True(t.DigitsTransposed && t.ReferenceEqual);
        Assert.Equal(1, t.DateDifferenceDays);
        Assert.Contains("amount_digits_transposed", t.Signals);
        Assert.Contains("amount_equal", found[0].Signals);
    }

    [Fact]
    public void Opposite_sign_records_outside_the_window_and_unrelated_records_are_not_candidates()
    {
        var payment = Tx(-1734.85m, "Payment Orkid Medical Supplies");
        var late = Tx(1734.85m, "Receipt Orkid Medical", dayOffset: 15);
        var unrelated = Tx(512.10m, "Receipt from Harmoni Cleaning Services");

        Assert.Empty(CandidateFinder.Find(Bank, [payment, late, unrelated]));
    }

    [Fact]
    public void A_name_alone_is_enough_for_a_lead_and_results_are_capped()
    {
        var byName = Enumerable.Range(1, 8).Select(i => Tx(100m * i, "Receipt Orkid Medical Supplies", dayOffset: i)).ToList();
        var found = CandidateFinder.Find(Bank, byName);
        Assert.Equal(CandidateOptions.Default.MaxCandidates, found.Count);
        Assert.All(found, f => Assert.Contains("name_similar", f.Signals));
        Assert.Equal(byName.Take(5).Select(c => c.Id), found.Select(f => f.CashbookTransactionId)); // closest dates first
    }

    [Theory]
    [InlineData("1734.85", "1743.85", true)]
    [InlineData("-250.00", "-205.00", true)]
    [InlineData("100.00", "100.09", false)] // difference divides by 9, but the digits differ
    [InlineData("1734.85", "1734.85", false)]
    [InlineData("1000.00", "100.00", false)]
    public void Transposition_needs_the_same_digits_in_another_order(string a, string b, bool expected) =>
        Assert.Equal(expected, CandidateFinder.DigitsTransposed(decimal.Parse(a), decimal.Parse(b)));
}
