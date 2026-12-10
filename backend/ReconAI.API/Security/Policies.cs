using ReconAI.Domain.Enums;

namespace ReconAI.API.Security;

/// <summary>Role → permission mapping from proposal §5 (User roles).</summary>
public static class Policies
{
    public const string ManageOrganization = nameof(ManageOrganization);
    public const string OperateReconciliation = nameof(OperateReconciliation);
    public const string ReviewMatches = nameof(ReviewMatches);
    public const string ReadRecords = nameof(ReadRecords);
    public const string ManageDocuments = nameof(ManageDocuments);

    public static readonly IReadOnlyDictionary<string, UserRole[]> Map = new Dictionary<string, UserRole[]>
    {
        [ManageOrganization] = [UserRole.Admin],
        [OperateReconciliation] = [UserRole.FinanceOfficer],
        [ReviewMatches] = [UserRole.FinanceManager],
        [ReadRecords] = [UserRole.Admin, UserRole.FinanceOfficer, UserRole.FinanceManager, UserRole.Auditor],
        // Proposal section 5: "Admin: manage users, organization settings and documents."
        [ManageDocuments] = [UserRole.Admin],
    };
}
