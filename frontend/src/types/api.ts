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
