namespace ReconAI.Domain.Enums;

public enum UserRole { Admin, FinanceOfficer, FinanceManager, Auditor }

public enum TransactionSource { Bank, Cashbook }

public enum ImportStatus { Pending, Completed, Failed }

public enum ReconciliationRunStatus { Pending, Running, Completed, Failed }

/// <summary>Status of a bank↔cashbook pair. Kept separate from investigation status (proposal §8).</summary>
public enum MatchStatus { Suggested, Matched, Rejected }

public enum MatchMethod
{
    ExactAmountExactReference = 1,
    ExactAmountExactDate = 2,
    ExactAmountSimilarDescription = 3,
    ExactAmountDateTolerance = 4,
    SimilarReferenceAmountDate = 5,
    Manual = 99,
}

public enum InvestigationStatus { Open, Investigating, Resolved }

public enum DocumentType { Policy, Receipt, RemittanceAdvice, Invoice, BankStatement, HistoricalCase, Other }

public enum DocumentStatus { Uploaded, Processing, Ready, Failed }
