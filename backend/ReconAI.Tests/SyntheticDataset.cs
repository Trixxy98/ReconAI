using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Imports;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;
using ReconAI.Infrastructure.Auditing;
using ReconAI.Infrastructure.Imports;

namespace ReconAI.Tests;

/// <summary>
/// The synthetic bank statement and cashbook, imported through the real import pipeline, plus ground truth.
/// Row numbers are 1-based data rows (= SourceRowNumber = ground-truth row numbers).
/// </summary>
public sealed class SyntheticDataset
{
    public required IReadOnlyDictionary<int, BankTransaction> Bank { get; init; }
    public required IReadOnlyDictionary<int, CashbookTransaction> Cashbook { get; init; }
    public required IReadOnlyList<ExpectedMatch> ExpectedMatches { get; init; }
    public required IReadOnlyList<RowLabel> BankLabels { get; init; }
    public required IReadOnlyList<RowLabel> CashbookLabels { get; init; }

    /// <summary>CashbookRows has two entries for a duplicate posting: either is an acceptable match.</summary>
    public sealed record ExpectedMatch(int BankRow, IReadOnlyList<int> CashbookRows, string Scenario, int AmbiguousCandidates);

    public sealed record RowLabel(int Row, string EventId, string Scenario, string ExpectedStatus, string? ExceptionType);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static SyntheticDataset? _cached;

    /// <summary>Imported once per test run; callers must not modify the entities.</summary>
    public static async Task<SyntheticDataset> LoadAsync()
    {
        await Gate.WaitAsync();
        try { return _cached ??= await Build(); }
        finally { Gate.Release(); }
    }

    private static async Task<SyntheticDataset> Build()
    {
        var dir = FindDatasets();
        var name = Guid.NewGuid().ToString();
        var (seed, _) = TestDb.Create(name);
        var org = new Organization { Name = "Demo" };
        var account = new BankAccount { OrganizationId = org.Id, Name = "Main", BankName = "X", AccountNumber = "111111", Currency = "MYR" };
        seed.AddRange(org, account);
        await seed.SaveChangesAsync();

        var (db, user) = TestDb.Create(name);
        user.UserId = Guid.NewGuid();
        user.OrganizationId = org.Id;
        var service = new ImportService(db, [new CsvTableReader()], new AuditLogger(db, user), user);
        foreach (var (source, path) in new[]
                 {
                     (TransactionSource.Bank, "bank-statements/synthetic_bank_statement.csv"),
                     (TransactionSource.Cashbook, "cashbook/synthetic_cashbook.csv"),
                 })
        {
            var outcome = await service.ImportAsync(new ImportCommand(account.Id, source, Path.GetFileName(path),
                File.OpenRead(Path.Combine(dir, path)), null), default);
            if (outcome.Kind != ImportOutcomeKind.Imported) throw new InvalidOperationException($"{path}: {outcome.Kind}");
        }

        return new SyntheticDataset
        {
            Bank = await db.BankTransactions.AsNoTracking().ToDictionaryAsync(t => t.SourceRowNumber!.Value),
            Cashbook = await db.CashbookTransactions.AsNoTracking().ToDictionaryAsync(t => t.SourceRowNumber!.Value),
            ExpectedMatches = Csv(dir, "expected_matches.csv")
                .Select(f => new ExpectedMatch(Int(f[0]), f[1].Split('|').Select(Int).ToList(), f[3], Int(f[7])))
                .ToList(),
            BankLabels = Csv(dir, "bank_labels.csv").Select(f => new RowLabel(Int(f[0]), f[1], f[2], f[3], NullIfEmpty(f[4]))).ToList(),
            CashbookLabels = Csv(dir, "cashbook_labels.csv").Select(f => new RowLabel(Int(f[0]), f[2], f[3], f[4], NullIfEmpty(f[5]))).ToList(),
        };
    }

    private static IEnumerable<string[]> Csv(string dir, string file) =>
        File.ReadAllLines(Path.Combine(dir, "ground-truth", file)).Skip(1).Select(l => l.Split(','));

    private static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);
    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    /// <summary>
    /// A fixed pseudo-random order (by row number). Evaluations use it so that tie-breaks cannot line up with
    /// the order ground truth was generated in, while every run of the test sees exactly the same order.
    /// </summary>
    public static IEnumerable<T> Shuffled<T>(IReadOnlyDictionary<int, T> rows) =>
        rows.OrderBy(kv => (kv.Key * 2654435761L) % 4294967291L).Select(kv => kv.Value);

    public static string FindDatasets()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "datasets", "ground-truth")))
                return Path.Combine(dir.FullName, "datasets");
        throw new DirectoryNotFoundException("datasets/ground-truth not found.");
    }
}
