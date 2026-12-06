using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Normalization;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;

namespace ReconAI.Application.Imports;

public sealed class ImportService(
    IAppDbContext db, IEnumerable<ITableReader> readers, IAuditLogger audit, ICurrentUser currentUser)
{
    public const int MaxErrorsReturned = 100;

    public async Task<ImportOutcome> ImportAsync(ImportCommand cmd, CancellationToken ct)
    {
        // Tenant filter: an account from another organisation is simply "not found".
        var account = await db.BankAccounts.FirstOrDefaultAsync(a => a.Id == cmd.BankAccountId, ct);
        if (account is null) return new ImportOutcome(ImportOutcomeKind.BankAccountNotFound);

        var reader = readers.FirstOrDefault(r => r.CanRead(cmd.FileName));
        if (reader is null)
            return new ImportOutcome(ImportOutcomeKind.UnsupportedFile, Message: "Only .csv and .xlsx files are supported.");

        using var buffer = new MemoryStream();
        await cmd.Content.CopyToAsync(buffer, ct);
        var hash = Convert.ToHexStringLower(SHA256.HashData(buffer.ToArray()));

        var existing = await db.ImportBatches
            .Where(b => b.BankAccountId == account.Id && b.Source == cmd.Source && b.FileHash == hash)
            .Select(b => (Guid?)b.Id).FirstOrDefaultAsync(ct);
        if (existing is not null)
            return new ImportOutcome(ImportOutcomeKind.AlreadyImported, ExistingBatchId: existing,
                Message: "This exact file has already been imported into this account.");

        RawTable table;
        try
        {
            buffer.Position = 0;
            table = reader.Read(buffer);
        }
        catch (InvalidDataException ex)
        {
            return new ImportOutcome(ImportOutcomeKind.UnsupportedFile, Message: ex.Message);
        }

        var result = TransactionFileParser.Parse(table, cmd.Mapping);
        if (!result.IsValid)
        {
            audit.Record(nameof(ImportBatch), null, "ImportRejected", new
            {
                BankAccountId = account.Id, Source = cmd.Source.ToString(), cmd.FileName, ErrorCount = result.Errors.Count,
            });
            await db.SaveChangesAsync(ct);
            return new ImportOutcome(ImportOutcomeKind.Rejected,
                Errors: result.Errors.Take(MaxErrorsReturned).ToList(), TotalErrorCount: result.Errors.Count);
        }

        var parsed = result.Transactions;
        var mapping = result.Mapping!;

        // Overlapping statements: rows already imported for this account from an earlier, different file.
        var from = parsed.Min(t => t.Date);
        var to = parsed.Max(t => t.Date);
        var alreadyImported = await ExistingRows(account.Id, cmd.Source, from, to, ct);
        var (txs, overlaps) = OverlapDetector.Split(parsed, alreadyImported);

        if (overlaps.Count > 0 && (cmd.OverlapMode == OverlapMode.Reject || txs.Count == 0))
        {
            audit.Record(nameof(ImportBatch), null, "ImportOverlapRejected", new
            {
                BankAccountId = account.Id, Source = cmd.Source.ToString(), cmd.FileName,
                OverlapCount = overlaps.Count, NewRowCount = txs.Count, Mode = cmd.OverlapMode.ToString(),
            });
            await db.SaveChangesAsync(ct);
            return new ImportOutcome(ImportOutcomeKind.Overlap,
                OverlappingRows: overlaps.Take(MaxErrorsReturned).ToList(), OverlapCount: overlaps.Count, NewRowCount: txs.Count,
                Message: txs.Count == 0
                    ? "Every row in this file has already been imported. Nothing new to add."
                    : $"{overlaps.Count} of {parsed.Count} rows are already in this account. Nothing was imported. " +
                      "Re-submit with overlapMode=Skip to import only the new rows.");
        }

        var warnings = OverlapDetector.DuplicatesWithinFile(txs).ToList();
        var periodStart = txs.Min(t => t.Date);
        var periodEnd = txs.Max(t => t.Date);
        var touching = await db.ImportBatches
            .Where(b => b.BankAccountId == account.Id && b.Source == cmd.Source
                        && b.PeriodStart <= periodEnd && b.PeriodEnd >= periodStart)
            .Select(b => b.FileName).ToListAsync(ct);
        if (touching.Count > 0)
            warnings.Add(new ImportWarning("PERIOD_OVERLAP",
                $"This file's period overlaps earlier imports: {string.Join(", ", touching)}. No identical rows were imported twice.", []));

        var batch = new ImportBatch
        {
            BankAccountId = account.Id,
            Source = cmd.Source,
            FileName = Path.GetFileName(cmd.FileName),
            FileHash = hash,
            RowCount = txs.Count,
            SkippedRowCount = overlaps.Count,
            Status = ImportStatus.Completed,
            ImportedByUserId = currentUser.UserId ?? throw new InvalidOperationException("Import requires a signed-in user."),
            PeriodStart = periodStart,
            PeriodEnd = periodEnd,
            ColumnMapping = JsonSerializer.Serialize(mapping),
        };
        db.ImportBatches.Add(batch);

        if (cmd.Source == TransactionSource.Bank)
            db.BankTransactions.AddRange(txs.Select(t => Fill(new BankTransaction { Description = t.Description }, t, batch)));
        else
            db.CashbookTransactions.AddRange(txs.Select(t =>
                Fill(new CashbookTransaction { Description = t.Description, VoucherNo = t.VoucherNo }, t, batch)));

        var summary = new ImportSummary(batch.Id, account.Id, cmd.Source, batch.FileName, txs.Count,
            batch.PeriodStart!.Value, batch.PeriodEnd!.Value,
            txs.Where(t => t.Amount > 0).Sum(t => t.Amount),
            -txs.Where(t => t.Amount < 0).Sum(t => t.Amount),
            mapping, overlaps.Count, warnings);

        audit.Record(nameof(ImportBatch), batch.Id.ToString(), "Imported", new
        {
            BankAccountId = account.Id, Source = cmd.Source.ToString(), batch.FileName, batch.RowCount,
            batch.SkippedRowCount, summary.PeriodStart, summary.PeriodEnd, summary.TotalMoneyIn, summary.TotalMoneyOut,
            WarningCount = warnings.Count,
        });

        try
        {
            // One SaveChanges = one database transaction: the batch and all its rows land together or not at all.
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Lost a race with a concurrent upload of the same file (unique index on file hash)?
            if (!await IsDuplicate(account.Id, cmd.Source, hash, ct)) throw;
            return new ImportOutcome(ImportOutcomeKind.AlreadyImported,
                Message: "This exact file was imported by another request at the same time.");
        }

        return new ImportOutcome(ImportOutcomeKind.Imported, summary);
    }

    private async Task<List<OverlapDetector.ExistingRow>> ExistingRows(
        Guid accountId, TransactionSource source, DateOnly from, DateOnly to, CancellationToken ct)
    {
        IQueryable<TransactionRecord> q = source == TransactionSource.Bank ? db.BankTransactions : db.CashbookTransactions;
        return await q.Where(t => t.BankAccountId == accountId && t.TransactionDate >= from && t.TransactionDate <= to)
            .Select(t => new OverlapDetector.ExistingRow(t.Id, t.TransactionDate, t.Amount, t.Description, t.NormalizedReference))
            .ToListAsync(ct);
    }

    private static T Fill<T>(T tx, ParsedTransaction p, ImportBatch batch) where T : TransactionRecord
    {
        tx.BankAccountId = batch.BankAccountId;
        tx.ImportBatchId = batch.Id;
        tx.SourceRowNumber = p.RowNumber;
        tx.TransactionDate = p.Date;
        tx.Amount = p.Amount;
        tx.Reference = p.Reference;
        tx.NormalizedDescription = TextNormalizer.NormalizeDescription(p.Description);
        tx.NormalizedReference = TextNormalizer.NormalizeReference(p.Reference, p.Description);
        return tx;
    }

    private async Task<bool> IsDuplicate(Guid accountId, TransactionSource source, string hash, CancellationToken ct)
    {
        // The failed batch is still tracked; detach everything before re-querying.
        if (db is DbContext ctx) ctx.ChangeTracker.Clear();
        return await db.ImportBatches.AnyAsync(b => b.BankAccountId == accountId && b.Source == source && b.FileHash == hash, ct);
    }
}
