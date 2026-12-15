using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;

namespace ReconAI.Application.Answers;

public sealed record PolicyQuestionRequest(string Question, IReadOnlyList<DocumentType>? DocumentTypes = null);

public sealed record AnswerClaimDto(string Statement, IReadOnlyList<string> SourceIds);

public sealed record RejectedClaimDto(string Statement, IReadOnlyList<string> SourceIds, string Reason);

public sealed record AnswerSourceDto(
    string Id, Guid DocumentId, string FileName, DocumentType DocumentType, int? PageNumber, string? SectionTitle,
    string Text, string Citation, double? Relevance, bool Truncated, bool Cited);

public sealed record PolicyAnswerDto(
    string Question, string Status, IReadOnlyList<AnswerClaimDto> Claims, IReadOnlyList<RejectedClaimDto> RejectedClaims,
    string Missing, IReadOnlyList<AnswerSourceDto> Sources, string Provider, string? Model, string PromptVersion,
    bool RequiresHumanReview = true);

public sealed class PolicyQuestionValidationException(string message) : Exception(message);

/// <summary>
/// Answers questions about policies and past cases from the organisation's documents (explanation only).
/// The AI service already checks citations and numbers; this service re-checks tenant ownership of every
/// source and drops claims that lean on a source it had to remove.
/// </summary>
public sealed class PolicyAnswerService(
    IAppDbContext db, IAiAnswerClient ai, IAuditLogger audit, ICurrentUser currentUser, ILogger<PolicyAnswerService> logger)
{
    public const int MaxQuestionLength = 1000;

    public async Task<PolicyAnswerDto> AskAsync(PolicyQuestionRequest request, CancellationToken ct)
    {
        var orgId = currentUser.OrganizationId ?? throw new InvalidOperationException("Questions require an organisation.");
        var question = request.Question?.Trim() ?? "";
        if (question.Length < 3) throw new PolicyQuestionValidationException("Ask a question of at least 3 characters.");
        if (question.Length > MaxQuestionLength)
            throw new PolicyQuestionValidationException($"Keep the question under {MaxQuestionLength} characters.");

        var result = await ai.AnswerPolicyQuestionAsync(orgId, question, request.DocumentTypes, ct);

        var ids = result.Sources.Select(s => s.DocumentId).Distinct().ToList();
        var allowed = await db.Documents
            .Where(d => ids.Contains(d.Id) && d.Status == DocumentStatus.Ready)
            .Select(d => new { d.Id, d.DocumentType })
            .ToDictionaryAsync(d => d.Id, d => d.DocumentType, ct);
        var sources = result.Sources.Where(s => allowed.ContainsKey(s.DocumentId)).ToList();
        var removed = result.Sources.Where(s => !allowed.ContainsKey(s.DocumentId)).Select(s => s.Id).ToHashSet();
        if (removed.Count > 0)
            logger.LogWarning("Removed {Count} answer source(s) outside organisation {Org} or not ready", removed.Count, orgId);

        var claims = result.Claims.Where(c => !c.SourceIds.Any(removed.Contains)).ToList();
        var rejected = result.RejectedClaims.Select(r => new RejectedClaimDto(r.Statement, r.SourceIds, r.Reason))
            .Concat(result.Claims.Where(c => c.SourceIds.Any(removed.Contains))
                .Select(c => new RejectedClaimDto(c.Statement, c.SourceIds, "cites a source outside your organisation")))
            .ToList();
        var status = result.Status == "answered" && claims.Count == 0 ? "insufficient_evidence" : result.Status;
        var cited = claims.SelectMany(c => c.SourceIds).ToHashSet();

        audit.Record(nameof(Document), null, "PolicyQuestion", new
        {
            Question = question, request.DocumentTypes, Status = status, result.Provider, result.Model, result.PromptVersion,
            Claims = claims.Count, Rejected = rejected.Count, RemovedSources = removed.Count,
            CitedDocuments = sources.Where(s => cited.Contains(s.Id)).Select(s => s.DocumentId).Distinct(),
            result.InputTokens, result.OutputTokens, result.LatencyMs,
        });
        await db.SaveChangesAsync(ct);

        return new PolicyAnswerDto(
            question, status,
            claims.Select(c => new AnswerClaimDto(c.Statement, c.SourceIds)).ToList(),
            rejected, result.Missing,
            sources.Select(s => new AnswerSourceDto(s.Id, s.DocumentId, s.FileName, allowed[s.DocumentId], s.PageNumber,
                s.SectionTitle, s.Text, s.Citation, s.Relevance, s.Truncated, cited.Contains(s.Id))).ToList(),
            result.Provider, result.Model, result.PromptVersion);
    }
}
