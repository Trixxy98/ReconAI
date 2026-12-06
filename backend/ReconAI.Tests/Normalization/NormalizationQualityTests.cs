using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Imports;
using ReconAI.Application.Normalization;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;
using ReconAI.Infrastructure.Auditing;
using ReconAI.Infrastructure.Imports;
using Xunit.Abstractions;

namespace ReconAI.Tests.Normalization;

/// <summary>
/// Measures normalisation on the synthetic dataset against ground truth. These numbers are what
/// week 3's description and reference rules will rely on, so a regression here fails the build.
/// </summary>
public class NormalizationQualityTests(ITestOutputHelper output)
{
    private sealed record Pair(string Scenario, TransactionRecord Bank, TransactionRecord Cashbook);

    [Fact]
    public async Task Normalisation_quality_on_synthetic_dataset()
    {
        var pairs = await LoadExpectedPairs();

        // 1. Descriptions of true pairs should look alike; descriptions of unrelated pairs should not.
        var named = pairs.Where(p => p.Bank.NormalizedDescription is not null).ToList();
        var trueSim = named.Select(p => TextNormalizer.Similarity(p.Bank.NormalizedDescription, p.Cashbook.NormalizedDescription)).ToList();
        var control = named.Zip(named.Skip(1).Append(named[0]),
            (a, b) => TextNormalizer.Similarity(a.Bank.NormalizedDescription, b.Cashbook.NormalizedDescription)).ToList();

        var trueHit = Rate(trueSim, s => s >= 0.5m);
        var falseHit = Rate(control, s => s >= 0.5m);
        var unnamed = pairs.Count - named.Count;

        // 2. References: raw equality vs normalised (incl. references recovered from descriptions).
        var rawRef = Rate(pairs, p => p.Bank.Reference is not null && p.Bank.Reference == p.Cashbook.Reference);
        var normRef = Rate(pairs, p => p.Bank.NormalizedReference is not null && p.Bank.NormalizedReference == p.Cashbook.NormalizedReference);
        var recovered = pairs.Count(p => p.Scenario == "missing_reference" && string.IsNullOrEmpty(p.Cashbook.Reference)
                                         && p.Bank.NormalizedReference == p.Cashbook.NormalizedReference);
        var cbBlank = pairs.Count(p => p.Scenario == "missing_reference" && string.IsNullOrEmpty(p.Cashbook.Reference));

        output.WriteLine($"expected pairs                         : {pairs.Count}");
        output.WriteLine($"bank description has no name (CHQ DEP)  : {unnamed}");
        output.WriteLine($"true pairs with similarity >= 0.5      : {trueHit:P1}");
        output.WriteLine($"unrelated pairs with similarity >= 0.5 : {falseHit:P1}");
        output.WriteLine($"mean similarity true / unrelated       : {trueSim.Average():0.000} / {control.Average():0.000}");
        output.WriteLine($"reference equal raw / normalised       : {rawRef:P1} / {normRef:P1}");
        output.WriteLine($"blank cashbook refs recovered from text: {recovered} of {cbBlank}");
        foreach (var g in named.Zip(trueSim).Where(x => x.Second < 0.5m).GroupBy(x => x.First.Scenario))
            output.WriteLine($"  low-similarity true pairs [{g.Key}]: {g.Count()}  e.g. '{g.First().First.Bank.Description}' vs '{g.First().First.Cashbook.Description}'");

        Assert.True(trueHit >= 0.95, $"true-pair similarity rate {trueHit:P1} < 95%");
        // The dataset has only 28 counterparties, so ~1 in 28 random pairs (3.6%) share one and *should* look
        // alike. Descriptions identify the counterparty, not the transaction: amount, date and reference do that.
        Assert.True(falseHit <= 0.08, $"unrelated-pair similarity rate {falseHit:P1} > 8%");
        Assert.True(normRef >= rawRef, "normalisation must never lose reference equality");
        Assert.Equal(cbBlank, recovered);
    }

    private static double Rate<T>(IReadOnlyCollection<T> items, Func<T, bool> predicate) =>
        items.Count == 0 ? 0 : items.Count(predicate) / (double)items.Count;

    private static async Task<List<Pair>> LoadExpectedPairs()
    {
        var datasets = FindDatasets();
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
                File.OpenRead(Path.Combine(datasets, path)), null), default);
            Assert.Equal(ImportOutcomeKind.Imported, outcome.Kind);
        }

        var bank = await db.BankTransactions.ToDictionaryAsync(t => t.SourceRowNumber!.Value);
        var cashbook = await db.CashbookTransactions.ToDictionaryAsync(t => t.SourceRowNumber!.Value);
        return File.ReadAllLines(Path.Combine(datasets, "ground-truth/expected_matches.csv")).Skip(1)
            .Select(l => l.Split(','))
            .Select(f => new Pair(f[3], bank[int.Parse(f[0], CultureInfo.InvariantCulture)],
                cashbook[int.Parse(f[1].Split('|')[0], CultureInfo.InvariantCulture)]))
            .ToList();
    }

    private static string FindDatasets()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "datasets", "ground-truth")))
                return Path.Combine(dir.FullName, "datasets");
        throw new DirectoryNotFoundException("datasets/ground-truth not found.");
    }
}
