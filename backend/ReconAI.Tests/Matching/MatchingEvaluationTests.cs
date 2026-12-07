using ReconAI.Application.Matching;
using ReconAI.Domain.Entities;
using Xunit.Abstractions;

namespace ReconAI.Tests.Matching;

/// <summary>
/// Runs the matching engine on the full synthetic dataset and scores it against ground truth with the
/// proposal's section 13 metrics. A regression below target fails the build.
/// </summary>
public class MatchingEvaluationTests(ITestOutputHelper output)
{
    private sealed record Metrics(
        double Precision, double Recall, double FalsePositiveRate, double UnmatchedRecall, double NonAmbiguousPrecision);

    [Fact]
    public async Task Matching_meets_proposal_targets_on_synthetic_dataset()
    {
        var m = await Evaluate(withBankReferences: true);
        Assert.True(m.Precision >= 0.98, $"precision {m.Precision:P2} < 98%");
        Assert.True(m.Recall >= 0.90, $"recall {m.Recall:P2} < 90%");
        Assert.True(m.FalsePositiveRate <= 0.02, $"false-positive rate {m.FalsePositiveRate:P2} > 2%");
        Assert.True(m.UnmatchedRecall >= 0.95, $"unmatched recall {m.UnmatchedRecall:P2} < 95%");
        // Mistakes must be flagged: a proposal the engine calls unambiguous should essentially never be wrong.
        Assert.True(m.NonAmbiguousPrecision >= 0.999, $"non-ambiguous precision {m.NonAmbiguousPrecision:P2} < 99.9%");
    }

    /// <summary>
    /// Stress case: a bank that sends no references at all. Rule 1 cannot fire, so the engine must rely on
    /// date, date tolerance and description (rules 2-4). The dataset matches mostly on reference otherwise,
    /// so this is the test that actually exercises rules 3 and 4.
    /// </summary>
    [Fact]
    public async Task Matching_without_bank_references()
    {
        var m = await Evaluate(withBankReferences: false);
        Assert.True(m.Precision >= 0.98, $"precision {m.Precision:P2} < 98%");
        Assert.True(m.Recall >= 0.90, $"recall {m.Recall:P2} < 90%");
        Assert.True(m.NonAmbiguousPrecision >= 0.999, $"non-ambiguous precision {m.NonAmbiguousPrecision:P2} < 99.9%");
    }

    private async Task<Metrics> Evaluate(bool withBankReferences)
    {
        var data = await SyntheticDataset.LoadAsync();
        var bankRow = data.Bank.ToDictionary(kv => kv.Value.Id, kv => kv.Key);
        var cashRow = data.Cashbook.ToDictionary(kv => kv.Value.Id, kv => kv.Key);

        // Order inputs by a hash of the id, not by file row: ground truth was generated in file order, and
        // tie-breaking on that order would make ambiguous picks look right by coincidence.
        var result = MatchingEngine.Match(
            data.Bank.Values.OrderBy(t => t.Id).Select(t => Input(t) with
            {
                NormalizedReference = withBankReferences ? t.NormalizedReference : null,
            }).ToList(),
            data.Cashbook.Values.OrderBy(t => t.Id).Select(Input).ToList());
        output.WriteLine(withBankReferences ? "== full dataset" : "== bank references removed");

        var expected = data.ExpectedMatches.ToDictionary(m => m.BankRow);
        bool Correct(MatchProposal p) =>
            expected.TryGetValue(bankRow[p.BankTransactionId], out var e) && e.CashbookRows.Contains(cashRow[p.CashbookTransactionId]);

        var proposals = result.Proposals;
        var correct = proposals.Count(Correct);
        var precision = correct / (double)proposals.Count;
        var recall = correct / (double)expected.Count;
        var fpr = 1 - precision;

        // Unmatched detection: rows ground truth says have no counterpart, left unmatched by the engine.
        // For a duplicate posting either copy may be the one left over, so it is scored per pair.
        var unmatchedBank = result.UnmatchedBank.Select(id => bankRow[id]).ToHashSet();
        var unmatchedCash = result.UnmatchedCashbook.Select(id => cashRow[id]).ToHashSet();
        var dupGroups = data.ExpectedMatches.Where(m => m.CashbookRows.Count > 1).ToList();
        var dupRows = dupGroups.SelectMany(m => m.CashbookRows).ToHashSet();
        var expUnmatchedBank = data.BankLabels.Where(l => l.ExpectedStatus == "UNMATCHED").ToList();
        var expUnmatchedCash = data.CashbookLabels.Where(l => l.ExpectedStatus == "UNMATCHED" && !dupRows.Contains(l.Row)).ToList();
        var detected = expUnmatchedBank.Count(l => unmatchedBank.Contains(l.Row))
                       + expUnmatchedCash.Count(l => unmatchedCash.Contains(l.Row))
                       + dupGroups.Count(g => g.CashbookRows.Count(unmatchedCash.Contains) == 1);
        var unmatchedTotal = expUnmatchedBank.Count + expUnmatchedCash.Count + dupGroups.Count;
        var unmatchedRecall = detected / (double)unmatchedTotal;

        var ambiguous = proposals.Where(p => p.Ambiguous).ToList();
        var clear = proposals.Where(p => !p.Ambiguous).ToList();
        var clearPrecision = clear.Count(Correct) / (double)clear.Count;
        output.WriteLine($"proposals {proposals.Count}, correct {correct}, expected {expected.Count}");
        output.WriteLine($"precision           {precision:P2}   (target >= 98%)");
        output.WriteLine($"recall              {recall:P2}   (target >= 90%)");
        output.WriteLine($"false-positive rate {fpr:P2}   (target <= 2%)");
        output.WriteLine($"unmatched recall    {unmatchedRecall:P2}   (target >= 95%)  {detected}/{unmatchedTotal}");
        output.WriteLine($"ambiguous proposals {ambiguous.Count}, of which correct {ambiguous.Count(Correct)}");
        output.WriteLine($"precision of non-ambiguous proposals {clearPrecision:P2}");
        output.WriteLine("");
        output.WriteLine("rule                  proposals  correct  precision");
        foreach (var g in proposals.GroupBy(p => p.Rule).OrderBy(g => g.Key))
            output.WriteLine($"{(int)g.Key} {g.Key,-20} {g.Count(),9} {g.Count(Correct),8} {g.Count(Correct) / (double)g.Count(),10:P1}");
        output.WriteLine("");
        var found = proposals.Where(Correct).Select(p => bankRow[p.BankTransactionId]).ToHashSet();
        output.WriteLine("scenario              expected   found   recall");
        foreach (var g in data.ExpectedMatches.GroupBy(m => m.Scenario).OrderBy(g => g.Key))
            output.WriteLine($"{g.Key,-20} {g.Count(),9} {g.Count(m => found.Contains(m.BankRow)),7} {g.Count(m => found.Contains(m.BankRow)) / (double)g.Count(),8:P1}");
        output.WriteLine("");
        foreach (var p in proposals.Where(p => !Correct(p)).Take(8))
        {
            var b = data.Bank[bankRow[p.BankTransactionId]];
            var c = data.Cashbook[cashRow[p.CashbookTransactionId]];
            var truth = data.BankLabels.First(l => l.Row == bankRow[p.BankTransactionId]);
            output.WriteLine($"WRONG {p.Rule} {p.Score} amb={p.Ambiguous} | bank#{bankRow[p.BankTransactionId]} {b.TransactionDate} {b.Amount} '{b.Description}' {b.NormalizedReference} [{truth.Scenario}/{truth.ExpectedStatus}]"
                             + $" | cb#{cashRow[p.CashbookTransactionId]} {c.TransactionDate} '{c.Description}' {c.NormalizedReference}");
        }

        return new Metrics(precision, recall, fpr, unmatchedRecall, clearPrecision);
    }

    private static MatchInput Input(TransactionRecord t) =>
        new(t.Id, t.TransactionDate, t.Amount, t.NormalizedDescription, t.NormalizedReference);
}
