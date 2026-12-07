import type { ExceptionType, MatchMethod, RunStatus } from '../../types/api'

/** Proposal section 12 rule numbers and wording. */
export const ruleLabels: Record<MatchMethod, { no: string; label: string }> = {
  ExactAmountExactReference: { no: '1', label: 'Exact amount + reference' },
  ExactAmountExactDate: { no: '2', label: 'Exact amount + date' },
  ExactAmountSimilarDescription: { no: '3', label: 'Exact amount + similar description' },
  ExactAmountDateTolerance: { no: '4', label: 'Exact amount + date within tolerance' },
  SimilarReferenceAmountDate: { no: '5', label: 'Similar reference + amount + date' },
  Manual: { no: 'M', label: 'Manual' },
}

export const exceptionLabels: Record<ExceptionType, { label: string; hint: string }> = {
  BankCharge: { label: 'Bank charge', hint: 'Fee or duty not yet in the cashbook' },
  MissingLedgerEntry: { label: 'Missing ledger entry', hint: 'Bank entry with no cashbook record' },
  AmountMismatch: { label: 'Amount mismatch', hint: 'Same reference, different amount' },
  DuplicatePosting: { label: 'Duplicate posting', hint: 'Cashbook entry recorded twice' },
  OutstandingCheque: { label: 'Outstanding cheque', hint: 'Issued, not yet presented' },
  DepositInTransit: { label: 'Deposit in transit', hint: 'Booked near period end, not yet credited' },
  Unexplained: { label: 'Unexplained', hint: 'No rule applies; investigate' },
}

export const runStatusClass: Record<RunStatus, string> = {
  Pending: 'bg-slate-100 text-slate-700',
  Running: 'bg-sky-100 text-sky-800',
  Completed: 'bg-emerald-100 text-emerald-800',
  Failed: 'bg-red-100 text-red-800',
  Superseded: 'bg-slate-100 text-slate-500',
}
