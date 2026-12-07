namespace ReconAI.Domain.Enums;

public enum UserRole { Admin, FinanceOfficer, FinanceManager, Auditor }

public enum TransactionSource { Bank, Cashbook }

public enum ImportStatus { Pending, Completed, Failed }

/// <summary>Superseded: a newer run over an overlapping period replaced this run's open suggestions.</summary>
public enum ReconciliationRunStatus { Pending, Running, Completed, Failed, Superseded }

/// <summary>Status of a bank↔cashbook pair. Kept separate from investigation status (proposal §8).</summary>
/// <summary>Superseded: an unreviewed suggestion replaced by a newer run. Kept for history, never deleted.</summary>
public enum MatchStatus { Suggested, Matched, Rejected, Superseded }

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
