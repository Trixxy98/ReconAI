using ReconAI.Application.Matching;
using ReconAI.Application.Reconciliation;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;
using Xunit.Abstractions;

namespace ReconAI.Tests.Reconciliation;

/// <summary>Classifies what the engine leaves unmatched and scores it against ground-truth exception labels.</summary>
public class ExceptionEvaluationTests(ITestOutputHelper output)
{
    private static readonly Dictionary<string, ExceptionType> Labels = new()
    {
        ["BANK_CHARGE"] = ExceptionType.BankCharge,
        ["MISSING_LEDGER_ENTRY"] = ExceptionType.MissingLedgerEntry,
        ["AMOUNT_MISMATCH"] = ExceptionType.AmountMismatch,
        ["DUPLICATE_POSTING"] = ExceptionType.DuplicatePosting,
        ["OUTSTANDING_CHEQUE"] = ExceptionType.OutstandingCheque,
        ["DEPOSIT_IN_TRANSIT"] = ExceptionType.DepositInTransit,
    };

    [Fact]
    public async Task Exception_classification_on_synthetic_dataset()
    {
        var data = await SyntheticDataset.LoadAsync();
        var bank = SyntheticDataset.Shuffled(data.Bank).Cast<TransactionRecord>().ToList();
        var cash = SyntheticDataset.Shuffled(data.Cashbook).Cast<TransactionRecord>().ToList();
        var match = MatchingEngine.Match(bank.Select(Input).ToList(), cash.Select(Input).ToList());
        var taken = match.Proposals.SelectMany(p => new[] { p.BankTransactionId, p.CashbookTransactionId }).ToHashSet();

        var classified = ExceptionClassifier.Classify(
            bank.Select(t => Tx(t, taken)).ToList(), cash.Select(t => Tx(t, taken)).ToList(),
            new DateOnly(2026, 7, 1), new DateOnly(2026, 12, 31));

        // Truth per transaction. For a duplicate posting either copy may be the leftover one, so the label
        // follows whichever copy the engine left unmatched.
        var truth = new Dictionary<Guid, ExceptionType>();
        foreach (var l in data.BankLabels.Where(l => l.ExceptionType is not null))
            truth[data.Bank[l.Row].Id] = Labels[l.ExceptionType!];
        foreach (var l in data.CashbookLabels.Where(l => l.ExceptionType is not null && l.ExceptionType != "DUPLICATE_POSTING"))
            truth[data.Cashbook[l.Row].Id] = Labels[l.ExceptionType!];
        foreach (var g in data.ExpectedMatches.Where(m => m.CashbookRows.Count > 1))
            foreach (var row in g.CashbookRows.Where(r => !taken.Contains(data.Cashbook[r].Id)))
                truth[data.Cashbook[row].Id] = ExceptionType.DuplicatePosting;

        var correct = classified.Count(c => truth.TryGetValue(c.TransactionId, out var t) && t == c.Type);
        var accuracy = correct / (double)truth.Count;
        output.WriteLine($"exceptions expected {truth.Count}, classified {classified.Count}, correct {correct} ({accuracy:P2})");
        output.WriteLine("type                 expected  predicted  correct  precision  recall");
        foreach (var type in Enum.GetValues<ExceptionType>())
        {
            var exp = truth.Count(kv => kv.Value == type);
            var pred = classified.Where(c => c.Type == type).ToList();
            var ok = pred.Count(c => truth.TryGetValue(c.TransactionId, out var t) && t == type);
            output.WriteLine($"{type,-20} {exp,8} {pred.Count,10} {ok,8} {(pred.Count == 0 ? 1 : ok / (double)pred.Count),10:P1} {(exp == 0 ? 1 : ok / (double)exp),7:P1}");
        }
        foreach (var c in classified.Where(c => !truth.TryGetValue(c.TransactionId, out var t) || t != c.Type).Take(6))
            output.WriteLine($"WRONG {c.Side} {c.Type} (truth {(truth.TryGetValue(c.TransactionId, out var t) ? t : "none")}): {c.Reason}");

        // Amount mismatches must point at the right counterpart.
        var mismatchPairs = classified.Where(c => c.Type == ExceptionType.AmountMismatch && c.Side == TransactionSource.Bank)
            .Select(c => (c.TransactionId, c.CounterpartId!.Value)).ToHashSet();
        var expectedPairs = data.BankLabels.Where(l => l.ExceptionType == "AMOUNT_MISMATCH")
            .Select(l => l.Row).Select(r => data.Bank[r].Id)
            .Select(id => (id, data.CashbookLabels
                .Where(c => c.ExceptionType == "AMOUNT_MISMATCH" && data.Cashbook[c.Row].NormalizedReference == bank.First(b => b.Id == id).NormalizedReference)
                .Select(c => data.Cashbook[c.Row].Id).FirstOrDefault()))
            .ToHashSet();
        output.WriteLine($"amount-mismatch counterparts correct: {mismatchPairs.Intersect(expectedPairs).Count()} of {expectedPairs.Count}");

        // A wrong (ambiguous) match pick leaves its true partners unmatched, so a few extra exceptions are expected.
        Assert.InRange(classified.Count, truth.Count, truth.Count + 10);
        Assert.True(accuracy >= 0.95, $"exception accuracy {accuracy:P2} < 95%");
        Assert.Equal(expectedPairs.Count, mismatchPairs.Intersect(expectedPairs).Count());
    }

    private static MatchInput Input(TransactionRecord t) =>
        new(t.Id, t.TransactionDate, t.Amount, t.NormalizedDescription, t.NormalizedReference);

    private static ClassifierTx Tx(TransactionRecord t, HashSet<Guid> taken) =>
        new(t.Id, t.TransactionDate, t.Amount, t.Description, t.NormalizedDescription, t.NormalizedReference, taken.Contains(t.Id));
}
