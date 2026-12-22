export type UserRole = 'Admin' | 'FinanceOfficer' | 'FinanceManager' | 'Auditor'

export interface UserInfo {
  id: string
  email: string
  fullName: string
  role: UserRole
  organizationId: string
  organizationName: string
}

export interface LoginResponse {
  accessToken: string
  expiresAt: string
  user: UserInfo
}

export interface BankAccount {
  id: string
  name: string
  bankName: string
  accountNumberMasked: string
  currency: string
  createdAt: string
}

export interface AuditLogEntry {
  id: number
  userId: string | null
  entityType: string
  entityId: string | null
  action: string
  details: string | null
  createdAt: string
}

export const roleLabels: Record<UserRole, string> = {
  Admin: 'Admin',
  FinanceOfficer: 'Finance Officer',
  FinanceManager: 'Finance Manager',
  Auditor: 'Auditor',
}

export type TransactionSource = 'Bank' | 'Cashbook'
export type OverlapMode = 'Reject' | 'Skip'

export interface ColumnMapping {
  date?: string | null
  description?: string | null
  reference?: string | null
  amount?: string | null
  moneyIn?: string | null
  moneyOut?: string | null
  balance?: string | null
  voucherNo?: string | null
  dateFormat?: string | null
}

export interface ImportWarning {
  code: 'DUPLICATE_ROWS' | 'PERIOD_OVERLAP' | string
  message: string
  rows: number[]
}

export interface ImportSummary {
  batchId: string
  bankAccountId: string
  source: TransactionSource
  fileName: string
  rowCount: number
  periodStart: string
  periodEnd: string
  totalMoneyIn: number
  totalMoneyOut: number
  mapping: ColumnMapping
  skippedOverlapCount: number
  warnings: ImportWarning[]
}

export interface ImportError {
  row: number | null
  column: string | null
  message: string
}

export interface OverlappingRow {
  row: number
  date: string
  amount: number
  description: string
  existingTransactionId: string
}

/** Every outcome of an upload, as the backend reports it. */
export type ImportResult =
  | { kind: 'imported'; summary: ImportSummary }
  | { kind: 'rejected'; title: string; errors: ImportError[]; totalErrorCount: number }
  | { kind: 'overlap'; title: string; overlapCount: number; newRowCount: number; overlappingRows: OverlappingRow[] }
  | { kind: 'already_imported'; title: string }
  | { kind: 'failed'; title: string }

export interface ImportBatch {
  id: string
  bankAccountId: string
  source: TransactionSource
  fileName: string
  rowCount: number
  skippedRowCount: number
  periodStart: string | null
  periodEnd: string | null
  status: string
  createdAt: string
}

export interface Transaction {
  id: string
  sourceRowNumber: number | null
  date: string
  amount: number
  description: string
  reference: string | null
  normalizedDescription: string | null
  normalizedReference: string | null
  voucherNo: string | null
  importBatchId: string | null
}

export interface TransactionPage {
  items: Transaction[]
  total: number
  page: number
  pageSize: number
  totalMoneyIn: number
  totalMoneyOut: number
}

export interface TransactionFilter {
  bankAccountId: string
  from?: string
  to?: string
  search?: string
  page?: number
  pageSize?: number
}

export type RunStatus = 'Pending' | 'Running' | 'Completed' | 'Failed' | 'Superseded'
export type MatchStatus = 'Suggested' | 'Matched' | 'Rejected' | 'Superseded'
export type MatchMethod =
  | 'ExactAmountExactReference'
  | 'ExactAmountExactDate'
  | 'ExactAmountSimilarDescription'
  | 'ExactAmountDateTolerance'
  | 'SimilarReferenceAmountDate'
  | 'Manual'
export type ExceptionType =
  | 'BankCharge'
  | 'MissingLedgerEntry'
  | 'AmountMismatch'
  | 'DuplicatePosting'
  | 'OutstandingCheque'
  | 'DepositInTransit'
  | 'Unexplained'

export interface RunSummary {
  id: string
  bankAccountId: string
  periodStart: string
  periodEnd: string
  status: RunStatus
  createdAt: string
  completedAt: string | null
  engineVersion: number
  bankTransactions: number
  cashbookTransactions: number
  suggested: number
  ambiguous: number
  matched: number
  rejected: number
  superseded: number
  unmatchedBank: number
  unmatchedCashbook: number
  unmatchedBankAmount: number
  unmatchedCashbookAmount: number
  byRule: { method: MatchMethod; count: number }[]
}

export interface MatchEvidence {
  dateDiffDays: number
  referenceEqual: boolean
  referenceSimilar: boolean
  referenceConflict: boolean
  descriptionSimilarity: number
}

export interface MatchSide {
  id: string
  sourceRowNumber: number | null
  date: string
  amount: number
  description: string
  reference: string | null
  voucherNo: string | null
}

export interface Match {
  id: string
  status: MatchStatus
  method: MatchMethod
  score: number
  isAmbiguous: boolean
  competingCandidates: number
  evidence: MatchEvidence | null
  bank: MatchSide
  cashbook: MatchSide
}

export interface Paged<T> {
  items: T[]
  total: number
  page: number
  pageSize: number
}

export interface MatchFilter {
  status?: MatchStatus
  method?: MatchMethod
  ambiguous?: boolean
  page?: number
  pageSize?: number
}

export interface ExceptionItem {
  side: TransactionSource
  transactionId: string
  sourceRowNumber: number | null
  date: string
  amount: number
  description: string
  reference: string | null
  voucherNo: string | null
  type: ExceptionType
  reason: string
  counterpartId: string | null
  counterpartRowNumber: number | null
  amountDifference: number | null
}

export interface ExceptionCount {
  side: TransactionSource
  type: ExceptionType
  count: number
  amount: number
}

export interface ExceptionReport extends Paged<ExceptionItem> {
  counts: ExceptionCount[]
}

export interface ExceptionFilter {
  side?: TransactionSource
  type?: ExceptionType
  page?: number
  pageSize?: number
}

export interface ImportTotals {
  source: TransactionSource
  files: number
  rows: number
  periodStart: string | null
  periodEnd: string | null
  lastImportedAt: string | null
}

export interface Dashboard {
  bankAccountId: string
  imports: ImportTotals[]
  latestRun: RunSummary | null
  /** 0–1, computed by the backend. */
  bankAccountedForRate: number | null
  exceptions: ExceptionCount[]
}

// --- documents (RAG sources) -----------------------------------------------------------------------------

export type DocumentType = 'Policy' | 'Receipt' | 'RemittanceAdvice' | 'Invoice' | 'BankStatement' | 'HistoricalCase' | 'Other'
export type DocumentStatus = 'Uploaded' | 'Processing' | 'Ready' | 'Failed'

export const documentTypeLabels: Record<DocumentType, string> = {
  Policy: 'Policy',
  Receipt: 'Receipt',
  RemittanceAdvice: 'Remittance advice',
  Invoice: 'Invoice',
  BankStatement: 'Bank statement',
  HistoricalCase: 'Historical case',
  Other: 'Other',
}

export interface DocumentInfo {
  id: string
  fileName: string
  contentType: string
  sizeBytes: number
  documentType: DocumentType
  status: DocumentStatus
  version: number
  processingError: string | null
  chunkCount: number
  pageCount: number | null
  createdAt: string
  processedAt: string | null
}

export interface DocumentChunk {
  index: number
  text: string
  sectionTitle: string | null
  pageNumber: number | null
  metadata: string | null
}

export type DocumentUploadResult =
  | { kind: 'uploaded'; document: DocumentInfo }
  | { kind: 'duplicate'; title: string; existingDocumentId: string }
  | { kind: 'failed'; title: string }

// --- evidence search (FR08) ------------------------------------------------------------------------------

export interface SearchResult {
  documentId: string
  chunkId: string
  fileName: string
  documentType: DocumentType
  pageNumber: number | null
  sectionTitle: string | null
  text: string
  citation: string
  /** Reranker score in [0, 1]: how well the passage matches the question. Not a confidence in any conclusion. */
  relevance: number | null
  matchedTerms: string[]
  foundByMeaning: boolean
  foundByKeyword: boolean
}

export interface SearchResponse {
  query: string
  results: SearchResult[]
  embeddingModel: string | null
  reranker: string | null
}

// --- policy questions (explanation only) ----------------------------------------------------------------

export type AnswerStatus = 'answered' | 'insufficient_evidence' | 'refused' | 'invalid_output' | 'no_evidence'

export interface AnswerSource {
  id: string
  documentId: string
  fileName: string
  documentType: DocumentType
  pageNumber: number | null
  sectionTitle: string | null
  text: string
  citation: string
  relevance: number | null
  truncated: boolean
  cited: boolean
}

export interface PolicyAnswer {
  question: string
  status: AnswerStatus
  claims: { statement: string; sourceIds: string[] }[]
  rejectedClaims: { statement: string; sourceIds: string[]; reason: string }[]
  missing: string
  sources: AnswerSource[]
  provider: string
  model: string | null
  promptVersion: string
  requiresHumanReview: true
}

// --- Investigations (week 6) ---------------------------------------------------------------------------------

export type InvestigationStatus = 'Open' | 'Investigating' | 'Resolved'

export interface InvestigationSummary {
  id: string
  runId: string
  bankTransactionId: string
  date: string
  amount: number
  description: string
  status: InvestigationStatus
  createdAt: string
}

export interface TransactionFacts {
  id: string
  sourceRowNumber: number | null
  date: string
  amount: number
  description: string
  reference: string | null
  voucherNo: string | null
}

export type CandidateSignal =
  | 'amount_equal' | 'amount_digits_transposed' | 'reference_equal' | 'reference_similar' | 'name_similar' | 'same_date'

export interface CandidateFacts {
  cashbookTransactionId: string
  amountDifference: number
  dateDifferenceDays: number
  amountEqual: boolean
  digitsTransposed: boolean
  referenceEqual: boolean
  referenceSimilar: boolean
  nameSimilarity: number
  signals: CandidateSignal[]
}

export type AnalysisStatus = 'analysis_completed' | 'insufficient_evidence' | 'refused' | 'invalid_output'
export type CandidateAssessmentKind = 'likely_same_transaction' | 'possible' | 'unlikely'
export type SuggestedAction =
  | 'review_candidate_match' | 'prepare_correcting_entry_for_approval' | 'prepare_bank_charge_adjustment_for_approval'
  | 'record_bank_initiated_entry_for_approval' | 'move_to_suspense_and_identify_payer' | 'contact_bank'
  | 'no_action_timing_difference' | 'investigate_further'

export interface CitedStatement {
  statement: string
  sourceIds: string[]
}

export interface InvestigationAnalysis {
  recommendationId: string
  status: AnalysisStatus
  summary: CitedStatement | null
  findings: CitedStatement[]
  candidateAssessments: (CitedStatement & { recordId: string; cashbookTransactionId: string; assessment: CandidateAssessmentKind })[]
  conflicts: CitedStatement[]
  limitations: string[]
  suggestedAction: SuggestedAction
  actionReason: CitedStatement | null
  removed: (CitedStatement & { part: string; reason: string })[]
  notes: string[]
  records: { id: string; kind: string; text: string; transactionId: string | null }[]
  sources: {
    id: string
    documentId: string
    chunkId: string
    fileName: string
    documentType: DocumentType
    pageNumber: number | null
    sectionTitle: string | null
    text: string
    citation: string
    relevance: number | null
    cited: boolean
  }[]
  provider: string
  model: string | null
  promptVersion: string
  question: string | null
  analyzedAt: string
  analyzedByUserId: string
  requiresHumanApproval: true
}

export interface InvestigationDetails {
  id: string
  runId: string
  status: InvestigationStatus
  createdAt: string
  createdByUserId: string
  bankTransaction: TransactionFacts
  exception: {
    type: ExceptionType
    reason: string
    counterpartId: string | null
    counterpartRowNumber: number | null
    amountDifference: number | null
  } | null
  candidates: { record: TransactionFacts; facts: CandidateFacts }[]
  aiSummary: string | null
  resolutionNote: string | null
  resolvedAt: string | null
  latestAnalysis: InvestigationAnalysis | null
  analysisCount: number
}
