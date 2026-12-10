using ReconAI.Application.Matching;
using ReconAI.Application.Reconciliation;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;

namespace ReconAI.Tests.Evaluation;

public sealed record RuleMetrics(MatchRule Rule, int Proposals, int Correct);

public sealed record ScenarioMetrics(string Scenario, int Expected, int Found);

public sealed record ExceptionMetrics(ExceptionType Type, int Expected, int Predicted, int Correct);

public sealed record WrongProposal(int BankRow, int CashbookRow, MatchRule Rule, decimal Score, bool Ambiguous, string Scenario);

/// <summary>Proposal section 13 metrics for one evaluation scenario. Pure numbers; no formatting.</summary>
public sealed record EvaluationResult(
    string Name,
    int Expected,
    int Proposals,
    int Correct,
    int UnmatchedExpected,
    int UnmatchedDetected,
    int Ambiguous,
    int AmbiguousCorrect,
    IReadOnlyList<RuleMetrics> ByRule,
    IReadOnlyList<ScenarioMetrics> ByScenario,
    IReadOnlyList<ExceptionMetrics> Exceptions,
    int ExceptionsExpected,
    int ExceptionsClassified,
    int ExceptionsCorrect,
    int MismatchCounterpartsExpected,
    int MismatchCounterpartsCorrect,
    IReadOnlyList<WrongProposal> Wrong)
{
    public double Precision => Ratio(Correct, Proposals);
    public double Recall => Ratio(Correct, Expected);
    public double FalsePositiveRate => 1 - Precision;
    public double UnmatchedRecall => Ratio(UnmatchedDetected, UnmatchedExpected);
    public double NonAmbiguousPrecision => Ratio(Correct - AmbiguousCorrect, Proposals - Ambiguous);
    public double ExceptionAccuracy => Ratio(ExceptionsCorrect, ExceptionsExpected);

    public static double Ratio(int a, int b) => b == 0 ? 1 : a / (double)b;
}

/// <summary>
/// Runs the matching engine and the exception classifier on the synthetic dataset and scores both against
/// ground truth. Shared by the target tests and the generated report so they can never disagree.
/// </summary>
public static class Evaluator
{
    public static readonly DateOnly PeriodStart = new(2026, 7, 1);
    public static readonly DateOnly PeriodEnd = new(2026, 12, 31);

    private static readonly Dictionary<string, ExceptionType> Labels = new()
    {
        ["BANK_CHARGE"] = ExceptionType.BankCharge,
        ["MISSING_LEDGER_ENTRY"] = ExceptionType.MissingLedgerEntry,
        ["AMOUNT_MISMATCH"] = ExceptionType.AmountMismatch,
        ["DUPLICATE_POSTING"] = ExceptionType.DuplicatePosting,
        ["OUTSTANDING_CHEQUE"] = ExceptionType.OutstandingCheque,
        ["DEPOSIT_IN_TRANSIT"] = ExceptionType.DepositInTransit,
    };

    /// <param name="withBankReferences">False simulates a bank that sends no references (exercises rules 2-4).</param>
    public static async Task<EvaluationResult> RunAsync(string name, bool withBankReferences)
    {
        var data = await SyntheticDataset.LoadAsync();
        var bankRow = data.Bank.ToDictionary(kv => kv.Value.Id, kv => kv.Key);
        var cashRow = data.Cashbook.ToDictionary(kv => kv.Value.Id, kv => kv.Key);
        var bank = SyntheticDataset.Shuffled(data.Bank).Cast<TransactionRecord>()
            .Select(t => withBankReferences ? t : Strip(t)).ToList();
        var cash = SyntheticDataset.Shuffled(data.Cashbook).Cast<TransactionRecord>().ToList();

        var result = MatchingEngine.Match(bank.Select(Input).ToList(), cash.Select(Input).ToList());

        // --- matching -------------------------------------------------------------------------------
        var expected = data.ExpectedMatches.ToDictionary(m => m.BankRow);
        bool Correct(MatchProposal p) =>
            expected.TryGetValue(bankRow[p.BankTransactionId], out var e) && e.CashbookRows.Contains(cashRow[p.CashbookTransactionId]);
        var proposals = result.Proposals;
        var found = proposals.Where(Correct).Select(p => bankRow[p.BankTransactionId]).ToHashSet();

        // Unmatched detection. For a duplicate posting either copy may be the leftover, so it is scored per pair.
        var unmatchedBank = result.UnmatchedBank.Select(id => bankRow[id]).ToHashSet();
        var unmatchedCash = result.UnmatchedCashbook.Select(id => cashRow[id]).ToHashSet();
        var dupGroups = data.ExpectedMatches.Where(m => m.CashbookRows.Count > 1).ToList();
        var dupRows = dupGroups.SelectMany(m => m.CashbookRows).ToHashSet();
        var expUnmatchedBank = data.BankLabels.Where(l => l.ExpectedStatus == "UNMATCHED").ToList();
        var expUnmatchedCash = data.CashbookLabels.Where(l => l.ExpectedStatus == "UNMATCHED" && !dupRows.Contains(l.Row)).ToList();
        var detected = expUnmatchedBank.Count(l => unmatchedBank.Contains(l.Row))
                       + expUnmatchedCash.Count(l => unmatchedCash.Contains(l.Row))
                       + dupGroups.Count(g => g.CashbookRows.Count(unmatchedCash.Contains) == 1);

        // --- exceptions -----------------------------------------------------------------------------
        var taken = proposals.SelectMany(p => new[] { p.BankTransactionId, p.CashbookTransactionId }).ToHashSet();
        var classified = ExceptionClassifier.Classify(
            bank.Select(t => Tx(t, taken)).ToList(), cash.Select(t => Tx(t, taken)).ToList(), PeriodStart, PeriodEnd);
        var truth = new Dictionary<Guid, ExceptionType>();
        foreach (var l in data.BankLabels.Where(l => l.ExceptionType is not null))
            truth[data.Bank[l.Row].Id] = Labels[l.ExceptionType!];
        foreach (var l in data.CashbookLabels.Where(l => l.ExceptionType is not null && l.ExceptionType != "DUPLICATE_POSTING"))
            truth[data.Cashbook[l.Row].Id] = Labels[l.ExceptionType!];
        foreach (var g in dupGroups)
            foreach (var row in g.CashbookRows.Where(r => !taken.Contains(data.Cashbook[r].Id)))
                truth[data.Cashbook[row].Id] = ExceptionType.DuplicatePosting;
        bool Right(ClassifiedException c) => truth.TryGetValue(c.TransactionId, out var t) && t == c.Type;

        // An amount mismatch is only useful if it points at the right other half (same ground-truth event).
        var eventOf = data.BankLabels.ToDictionary(l => data.Bank[l.Row].Id, l => l.EventId);
        foreach (var l in data.CashbookLabels) eventOf[data.Cashbook[l.Row].Id] = l.EventId;
        var bankMismatches = classified.Where(c => c.Type == ExceptionType.AmountMismatch && c.Side == TransactionSource.Bank).ToList();

        return new EvaluationResult(
            name,
            expected.Count,
            proposals.Count,
            proposals.Count(Correct),
            expUnmatchedBank.Count + expUnmatchedCash.Count + dupGroups.Count,
            detected,
            proposals.Count(p => p.Ambiguous),
            proposals.Count(p => p.Ambiguous && Correct(p)),
            proposals.GroupBy(p => p.Rule).OrderBy(g => g.Key)
                .Select(g => new RuleMetrics(g.Key, g.Count(), g.Count(Correct))).ToList(),
            data.ExpectedMatches.GroupBy(m => m.Scenario).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new ScenarioMetrics(g.Key, g.Count(), g.Count(m => found.Contains(m.BankRow)))).ToList(),
            Enum.GetValues<ExceptionType>()
                .Select(t => new ExceptionMetrics(t, truth.Count(kv => kv.Value == t), classified.Count(c => c.Type == t),
                    classified.Count(c => c.Type == t && Right(c))))
                .ToList(),
            truth.Count,
            classified.Count,
            classified.Count(Right),
            data.BankLabels.Count(l => l.ExceptionType == "AMOUNT_MISMATCH"),
            bankMismatches.Count(c => c.CounterpartId is { } cp && eventOf[cp] == eventOf[c.TransactionId]),
            proposals.Where(p => !Correct(p))
                .Select(p => new WrongProposal(bankRow[p.BankTransactionId], cashRow[p.CashbookTransactionId], p.Rule, p.Score,
                    p.Ambiguous, data.BankLabels.First(l => l.Row == bankRow[p.BankTransactionId]).Scenario))
                .OrderBy(w => w.BankRow)
                .ToList());
    }

    private static TransactionRecord Strip(TransactionRecord t) => new BankTransaction
    {
        Id = t.Id, TransactionDate = t.TransactionDate, Amount = t.Amount, Description = t.Description,
        NormalizedDescription = t.NormalizedDescription, NormalizedReference = null,
        SourceRowNumber = t.SourceRowNumber, BankAccountId = t.BankAccountId,
    };

    private static MatchInput Input(TransactionRecord t) =>
        new(t.Id, t.TransactionDate, t.Amount, t.NormalizedDescription, t.NormalizedReference);

    private static ClassifierTx Tx(TransactionRecord t, HashSet<Guid> taken) =>
        new(t.Id, t.TransactionDate, t.Amount, t.Description, t.NormalizedDescription, t.NormalizedReference, taken.Contains(t.Id));
}
