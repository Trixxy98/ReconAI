import type {
  AuditLogEntry,
  BankAccount,
  ColumnMapping,
  Dashboard,
  DocumentChunk,
  DocumentInfo,
  DocumentStatus,
  DocumentType,
  DocumentUploadResult,
  ExceptionFilter,
  ExceptionReport,
  ImportBatch,
  InvestigationAnalysis,
  InvestigationDetails,
  InvestigationSummary,
  ImportResult,
  LoginResponse,
  Match,
  MatchFilter,
  OverlapMode,
  Paged,
  RunSummary,
  SearchResponse,
  PolicyAnswer,
  TransactionFilter,
  TransactionPage,
  TransactionSource,
  UserInfo,
} from '../types/api'

const TOKEN_KEY = 'reconai.token'

export const tokenStore = {
  get: () => sessionStorage.getItem(TOKEN_KEY),
  set: (t: string) => sessionStorage.setItem(TOKEN_KEY, t),
  clear: () => sessionStorage.removeItem(TOKEN_KEY),
}

export class ApiError extends Error {
  readonly status: number
  /** Parsed problem-details body, when the server sent one. */
  readonly body: Record<string, unknown> | null
  constructor(status: number, message: string, body: Record<string, unknown> | null = null) {
    super(message)
    this.status = status
    this.body = body
  }
}

let onUnauthorized: () => void = () => {}
export const setUnauthorizedHandler = (fn: () => void) => {
  onUnauthorized = fn
}

async function request<T>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers)
  const token = tokenStore.get()
  if (token) headers.set('Authorization', `Bearer ${token}`)
  if (init.body && !(init.body instanceof FormData)) headers.set('Content-Type', 'application/json')

  const res = await fetch(`/api/v1${path}`, { ...init, headers })
  if (res.status === 401 && token) onUnauthorized()
  if (!res.ok) {
    let body: Record<string, unknown> | null = null
    try {
      body = await res.json()
    } catch {
      /* non-JSON error body */
    }
    throw new ApiError(res.status, (body?.title as string) ?? res.statusText, body)
  }
  const text = await res.text() // 202/204 and some 200s have no body
  return (text ? JSON.parse(text) : undefined) as T
}

function query(params: object): string {
  const q = new URLSearchParams()
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== null && v !== '') q.set(k, String(v))
  const s = q.toString()
  return s ? `?${s}` : ''
}

async function uploadImport(
  source: TransactionSource,
  bankAccountId: string,
  file: File,
  options: { mapping?: ColumnMapping; overlapMode?: OverlapMode } = {},
): Promise<ImportResult> {
  const form = new FormData()
  form.append('bankAccountId', bankAccountId)
  form.append('file', file)
  if (options.mapping) form.append('mapping', JSON.stringify(options.mapping))
  if (options.overlapMode) form.append('overlapMode', options.overlapMode)

  const path = source === 'Bank' ? '/imports/bank-statement' : '/imports/cashbook'
  try {
    return { kind: 'imported', summary: await request(path, { method: 'POST', body: form }) }
  } catch (e) {
    if (!(e instanceof ApiError)) throw e
    const b = e.body ?? {}
    if (e.status === 422)
      return { kind: 'rejected', title: e.message, errors: (b.errors as never) ?? [], totalErrorCount: (b.totalErrorCount as number) ?? 0 }
    if (e.status === 409 && b.code === 'overlap')
      return {
        kind: 'overlap',
        title: e.message,
        overlapCount: b.overlapCount as number,
        newRowCount: b.newRowCount as number,
        overlappingRows: (b.overlappingRows as never) ?? [],
      }
    if (e.status === 409) return { kind: 'already_imported', title: e.message }
    return { kind: 'failed', title: e.message }
  }
}

async function uploadDocument(file: File, documentType: DocumentType): Promise<DocumentUploadResult> {
  const form = new FormData()
  form.append('file', file)
  form.append('documentType', documentType)
  try {
    return { kind: 'uploaded', document: await request<DocumentInfo>('/documents', { method: 'POST', body: form }) }
  } catch (e) {
    if (!(e instanceof ApiError)) throw e
    if (e.status === 409) return { kind: 'duplicate', title: e.message, existingDocumentId: e.body?.existingDocumentId as string }
    return { kind: 'failed', title: e.message }
  }
}

/** Downloads through the API (the token cannot go in a link), then saves the file under its original name. */
async function downloadDocument(doc: DocumentInfo): Promise<void> {
  const res = await fetch(`/api/v1/documents/${doc.id}/content`, {
    headers: { Authorization: `Bearer ${tokenStore.get() ?? ''}` },
  })
  if (!res.ok) throw new ApiError(res.status, res.status === 410 ? 'The stored file is missing.' : 'Download failed')
  const url = URL.createObjectURL(await res.blob())
  const a = document.createElement('a')
  a.href = url
  a.download = doc.fileName
  a.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}

export const api = {
  login: (email: string, password: string) =>
    request<LoginResponse>('/auth/login', { method: 'POST', body: JSON.stringify({ email, password }) }),
  me: () => request<UserInfo>('/auth/me'),
  bankAccounts: () => request<BankAccount[]>('/bank-accounts'),
  auditLogs: (take = 20) => request<AuditLogEntry[]>(`/audit-logs?take=${take}`),
  importBatches: (bankAccountId?: string) => request<ImportBatch[]>(`/imports${query({ bankAccountId })}`),
  uploadImport,
  transactions: (source: TransactionSource, filter: TransactionFilter) =>
    request<TransactionPage>(`/transactions/${source === 'Bank' ? 'bank' : 'cashbook'}${query(filter)}`),
  dashboard: (bankAccountId: string) => request<Dashboard>(`/dashboard${query({ bankAccountId })}`),
  runs: (bankAccountId?: string) => request<RunSummary[]>(`/reconciliation-runs${query({ bankAccountId })}`),
  run: (id: string) => request<RunSummary>(`/reconciliation-runs/${id}`),
  startRun: (bankAccountId: string, periodStart: string, periodEnd: string) =>
    request<RunSummary>('/reconciliation-runs', {
      method: 'POST',
      body: JSON.stringify({ bankAccountId, periodStart, periodEnd }),
    }),
  runMatches: (id: string, filter: MatchFilter) => request<Paged<Match>>(`/reconciliation-runs/${id}/matches${query(filter)}`),
  documents: (filter: { type?: DocumentType; status?: DocumentStatus }) => request<DocumentInfo[]>(`/documents${query(filter)}`),
  uploadDocument,
  downloadDocument,
  reprocessDocument: (id: string) => request<void>(`/documents/${id}/reprocess`, { method: 'POST' }),
  search: (query: string, documentTypes?: DocumentType[]) =>
    request<SearchResponse>('/search', { method: 'POST', body: JSON.stringify({ query, documentTypes, topK: 10 }) }),
  askPolicy: (question: string, documentTypes?: DocumentType[]) =>
    request<PolicyAnswer>('/answers/policy', { method: 'POST', body: JSON.stringify({ question, documentTypes }) }),
  documentChunks: (id: string) => request<DocumentChunk[]>(`/documents/${id}/chunks`),
  runExceptions: (id: string, filter: ExceptionFilter) =>
    request<ExceptionReport>(`/reconciliation-runs/${id}/exceptions${query(filter)}`),
  investigations: (runId?: string) => request<InvestigationSummary[]>(`/investigations${query({ runId })}`),
  investigation: (id: string) => request<InvestigationDetails>(`/investigations/${id}`),
  openInvestigation: (runId: string, bankTransactionId: string) =>
    request<{ id: string }>('/investigations', { method: 'POST', body: JSON.stringify({ runId, bankTransactionId }) }),
  analyzeInvestigation: (id: string, question?: string) =>
    request<InvestigationAnalysis>(`/investigations/${id}/analyze`, {
      method: 'POST',
      body: JSON.stringify({ question: question?.trim() || null }),
    }),
}
