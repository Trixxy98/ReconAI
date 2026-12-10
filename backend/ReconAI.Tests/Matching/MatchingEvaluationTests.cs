using ReconAI.Tests.Evaluation;

namespace ReconAI.Tests.Matching;

/// <summary>
/// Proposal section 13 targets, checked on the synthetic dataset. A regression below target fails the build.
/// The numbers themselves are published in docs/evaluation/matching-report.md (see EvaluationReportTests).
/// </summary>
public class MatchingEvaluationTests
{
    [Fact]
    public async Task Matching_meets_proposal_targets_on_synthetic_dataset()
    {
        var m = await Evaluator.RunAsync("full", withBankReferences: true);
        Assert.True(m.Precision >= 0.98, $"precision {m.Precision:P2} < 98%");
        Assert.True(m.Recall >= 0.90, $"recall {m.Recall:P2} < 90%");
        Assert.True(m.FalsePositiveRate <= 0.02, $"false-positive rate {m.FalsePositiveRate:P2} > 2%");
        Assert.True(m.UnmatchedRecall >= 0.95, $"unmatched recall {m.UnmatchedRecall:P2} < 95%");
        // Mistakes must be flagged: a proposal the engine calls unambiguous should essentially never be wrong.
        Assert.True(m.NonAmbiguousPrecision >= 0.999, $"non-ambiguous precision {m.NonAmbiguousPrecision:P2} < 99.9%");
    }

    /// <summary>
    /// Stress case: a bank that sends no references. Rule 1 cannot fire, so the engine relies on date, date
    /// tolerance and description (rules 2-4); this is the case that actually exercises rules 3 and 4.
    /// </summary>
    [Fact]
    public async Task Matching_without_bank_references()
    {
        var m = await Evaluator.RunAsync("no-bank-references", withBankReferences: false);
        Assert.True(m.Precision >= 0.98, $"precision {m.Precision:P2} < 98%");
        Assert.True(m.Recall >= 0.90, $"recall {m.Recall:P2} < 90%");
        Assert.True(m.NonAmbiguousPrecision >= 0.999, $"non-ambiguous precision {m.NonAmbiguousPrecision:P2} < 99.9%");
    }
}
