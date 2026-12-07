using ReconAI.Application.Matching;

namespace ReconAI.Tests.Matching;

public class MatchingEngineTests
{
    private static readonly DateOnly D = new(2026, 10, 15);

    private static MatchInput Tx(int day, decimal amount, string? desc = null, string? reference = null) =>
        new(Guid.NewGuid(), D.AddDays(day), amount, desc, reference);

    [Theory]
    [InlineData(3, "INV202612450", "INV202612450", null, null, MatchRule.ExactReference)]
    [InlineData(0, null, "INV202612450", null, null, MatchRule.ExactDate)]
    [InlineData(2, null, null, "ABC ENTERPRISE", "ABC ENT", MatchRule.SimilarDescription)]
    [InlineData(2, null, null, "ABC ENTERPRISE", "XYZ TRADING", MatchRule.DateTolerance)]
    [InlineData(2, "INV20261245", "INV202612450", null, null, MatchRule.SimilarReference)]
    public void Each_rule_from_section_12(int bankDay, string? bankRef, string? cbRef, string? bankDesc, string? cbDesc, MatchRule rule)
    {
        var e = MatchingEngine.Evaluate(Tx(bankDay, 12450m, bankDesc, bankRef), Tx(0, 12450m, cbDesc, cbRef));
        Assert.Equal(rule, e!.Value.Rule);
    }

    [Fact]
    public void Proposal_example_from_section_12()
    {
        // 15 Oct RM12,450.00 TRF ABC ENTERPRISE  vs  16 Oct RM12,450.00 PAYMENT ABC ENT
        var e = MatchingEngine.Evaluate(Tx(0, -12450m, "ABC ENTERPRISE"), Tx(1, -12450m, "ABC ENT"));
        Assert.Equal(MatchRule.SimilarDescription, e!.Value.Rule);
        Assert.Equal(-1, e.Value.Features.DateDiffDays);
    }

    [Fact]
    public void Amount_must_be_exact_and_sign_must_agree()
    {
        Assert.Null(MatchingEngine.Evaluate(Tx(0, 100.00m, reference: "INV1234567"), Tx(0, 100.01m, reference: "INV1234567")));
        Assert.Null(MatchingEngine.Evaluate(Tx(0, 100m), Tx(0, -100m)));
    }

    [Fact]
    public void Date_tolerance_and_reference_window_are_limits()
    {
        var o = new MatchingOptions { DateToleranceDays = 3, ReferenceWindowDays = 10 };
        Assert.NotNull(MatchingEngine.Evaluate(Tx(3, 50m), Tx(0, 50m), o));
        Assert.Null(MatchingEngine.Evaluate(Tx(4, 50m), Tx(0, 50m), o));
        Assert.Equal(MatchRule.ExactReference, MatchingEngine.Evaluate(Tx(10, 50m, reference: "INV1234567"), Tx(0, 50m, reference: "INV1234567"), o)!.Value.Rule);
        Assert.Null(MatchingEngine.Evaluate(Tx(11, 50m, reference: "INV1234567"), Tx(0, 50m, reference: "INV1234567"), o));
    }

    [Fact]
    public void Conflicting_references_lower_the_score()
    {
        var agree = MatchingEngine.Evaluate(Tx(0, 50m, "ABC", "INV1111111"), Tx(0, 50m, "ABC", "INV1111111"))!.Value;
        var silent = MatchingEngine.Evaluate(Tx(0, 50m), Tx(0, 50m, reference: "INV1111111"))!.Value;
        var conflict = MatchingEngine.Evaluate(Tx(0, 50m, reference: "INV2222222"), Tx(0, 50m, reference: "INV1111111"))!.Value;
        Assert.True(agree.Score > silent.Score && silent.Score > conflict.Score);
        Assert.True(conflict.Features.ReferenceConflict);
        Assert.Equal(1.00m, agree.Score); // every feature agrees: the maximum
    }

    [Theory]
    [InlineData("INV202612450", "INV202612451", true)]  // one character
    [InlineData("INV20261245", "INV202612450", true)]   // truncated
    [InlineData("INV202612450", "INV202612461", false)] // two characters
    [InlineData("CHQ12", "CHQ13", false)]               // too short to judge
    [InlineData(null, "INV202612450", false)]
    public void Similar_references(string? a, string? b, bool similar) =>
        Assert.Equal(similar, MatchingEngine.ReferencesSimilar(a, b));

    [Fact]
    public void Assignment_is_one_to_one_and_prefers_the_better_candidate()
    {
        var bank = Tx(2, 500m, "ABC ENTERPRISE");
        var near = Tx(1, 500m, "ABC ENT");
        var far = Tx(-3, 500m, "ABC ENT");

        var r = MatchingEngine.Match([bank], [far, near]);

        var p = Assert.Single(r.Proposals);
        Assert.Equal(near.Id, p.CashbookTransactionId);
        Assert.Equal([far.Id], r.UnmatchedCashbook);
        Assert.Empty(r.UnmatchedBank);
    }

    [Fact]
    public void Indistinguishable_candidates_are_flagged_ambiguous()
    {
        var bank = Tx(0, 100m, "SERVICE");
        var r = MatchingEngine.Match([bank], [Tx(0, 100m, "SERVICE"), Tx(0, 100m, "SERVICE")]);

        var p = Assert.Single(r.Proposals);
        Assert.True(p.Ambiguous);
        Assert.Equal(1, p.CompetingCandidates);
    }

    [Fact]
    public void Clear_winner_is_not_ambiguous()
    {
        var r = MatchingEngine.Match(
            [Tx(0, 100m, reference: "INV1234567")],
            [Tx(0, 100m, reference: "INV1234567"), Tx(0, 100m)]);
        Assert.False(Assert.Single(r.Proposals).Ambiguous);
    }

    [Fact]
    public void Same_input_gives_same_output()
    {
        var bank = Enumerable.Range(0, 50).Select(i => Tx(i % 5, 100m * (i % 3 + 1))).ToList();
        var cash = Enumerable.Range(0, 50).Select(i => Tx(i % 4, 100m * (i % 3 + 1))).ToList();
        var a = MatchingEngine.Match(bank, cash);
        var b = MatchingEngine.Match(bank, cash);
        Assert.Equal(a.Proposals, b.Proposals);
    }
}
