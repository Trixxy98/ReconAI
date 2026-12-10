using ReconAI.Tests.Evaluation;

namespace ReconAI.Tests.Reconciliation;

/// <summary>Exception classification against ground-truth labels, on what the engine leaves unmatched.</summary>
public class ExceptionEvaluationTests
{
    [Fact]
    public async Task Exception_classification_on_synthetic_dataset()
    {
        var m = await Evaluator.RunAsync("full", withBankReferences: true);

        // A wrong (ambiguous) match pick leaves its true partners unmatched, so a few extra exceptions are expected.
        Assert.InRange(m.ExceptionsClassified, m.ExceptionsExpected, m.ExceptionsExpected + 10);
        Assert.True(m.ExceptionAccuracy >= 0.95, $"exception accuracy {m.ExceptionAccuracy:P2} < 95%");
        Assert.Equal(m.MismatchCounterpartsExpected, m.MismatchCounterpartsCorrect);
    }
}
