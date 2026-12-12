import { useEffect, useState, type FormEvent } from 'react'
import { useSearchParams } from 'react-router-dom'
import { useApi } from '../../hooks/useApi'
import { api } from '../../services/api'
import {
  documentTypeLabels,
  type DocumentInfo,
  type DocumentStatus,
  type DocumentType,
  type DocumentUploadResult,
} from '../../types/api'
import { useAuth } from '../auth/AuthContext'

const TYPES = Object.keys(documentTypeLabels) as DocumentType[]
const STATUSES: DocumentStatus[] = ['Uploaded', 'Processing', 'Ready', 'Failed']

const statusStyle: Record<DocumentStatus, string> = {
  Uploaded: 'bg-slate-100 text-slate-700',
  Processing: 'bg-sky-50 text-sky-800',
  Ready: 'bg-emerald-50 text-emerald-800',
  Failed: 'bg-red-50 text-red-800',
}
const statusLabel: Record<DocumentStatus, string> = {
  Uploaded: 'Waiting',
  Processing: 'Processing',
  Ready: 'Ready',
  Failed: 'Failed',
}

const formatSize = (n: number) => (n < 1024 * 1024 ? `${Math.max(1, Math.round(n / 1024))} KB` : `${(n / 1024 / 1024).toFixed(1)} MB`)

export function DocumentsPage() {
  const { user } = useAuth()
  const canManage = user?.role === 'Admin'
  const [params, setParams] = useSearchParams()
  const type = (params.get('type') as DocumentType | null) ?? undefined
  const status = (params.get('status') as DocumentStatus | null) ?? undefined
  const selected = params.get('doc')

  const setParam = (key: string, value: string | null) =>
    setParams((p) => {
      if (value) p.set(key, value)
      else p.delete(key)
      return p
    })

  const docs = useApi(() => api.documents({ type, status }), [type, status])
  const pending = docs.data?.some((d) => d.status === 'Uploaded' || d.status === 'Processing') ?? false

  // Processing happens in the background; refresh while anything is still in the queue.
  const { reload } = docs
  useEffect(() => {
    if (!pending) return
    const t = setInterval(reload, 3000)
    return () => clearInterval(t)
  }, [pending, reload])

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold">Documents</h1>
        <p className="text-sm text-slate-500">
          Policies, remittance advice, receipts and past cases used as evidence. Text is extracted, split into passages
          and indexed on this server; nothing is sent to an outside service.
        </p>
      </div>

      {canManage ? (
        <UploadForm onUploaded={docs.reload} />
      ) : (
        <p className="rounded-md bg-slate-50 px-3 py-2 text-sm text-slate-600">Only Admins can upload documents. You can view and download them.</p>
      )}

      <section className="rounded-xl border border-slate-200 bg-white">
        <div className="flex flex-wrap items-center gap-3 border-b border-slate-200 px-5 py-3">
          <h2 className="mr-auto font-semibold">Library</h2>
          <select aria-label="Type" value={type ?? ''} onChange={(e) => setParam('type', e.target.value || null)}
            className="rounded-md border border-slate-300 bg-white px-2 py-1.5 text-sm">
            <option value="">All types</option>
            {TYPES.map((t) => <option key={t} value={t}>{documentTypeLabels[t]}</option>)}
          </select>
          <select aria-label="Status" value={status ?? ''} onChange={(e) => setParam('status', e.target.value || null)}
            className="rounded-md border border-slate-300 bg-white px-2 py-1.5 text-sm">
            <option value="">All statuses</option>
            {STATUSES.map((s) => <option key={s} value={s}>{statusLabel[s]}</option>)}
          </select>
        </div>

        {docs.error && <p className="px-5 py-4 text-sm text-red-700">{docs.error}</p>}
        {!docs.data && docs.loading && <p className="px-5 py-4 text-sm text-slate-500">Loading…</p>}
        {docs.data?.length === 0 && <p className="px-5 py-4 text-sm text-slate-500">No documents yet.</p>}
        {docs.data && docs.data.length > 0 && (
          <table className="w-full text-sm">
            <thead className="bg-slate-50 text-left text-slate-500">
              <tr>
                <th className="px-5 py-2">File</th><th className="px-5 py-2">Type</th><th className="px-5 py-2">Status</th>
                <th className="px-5 py-2 text-right">Passages</th><th className="px-5 py-2 text-right">Size</th>
                <th className="px-5 py-2">Uploaded</th><th className="px-5 py-2"><span className="sr-only">Actions</span></th>
              </tr>
            </thead>
            <tbody>
              {docs.data.map((d) => (
                <DocumentRow key={d.id} doc={d} canManage={canManage} open={selected === d.id}
                  onToggle={() => setParam('doc', selected === d.id ? null : d.id)} onChanged={docs.reload} />
              ))}
            </tbody>
          </table>
        )}
      </section>
    </div>
  )
}

function UploadForm({ onUploaded }: { onUploaded: () => void }) {
  const [file, setFile] = useState<File | null>(null)
  const [type, setType] = useState<DocumentType>('Policy')
  const [busy, setBusy] = useState(false)
  const [result, setResult] = useState<DocumentUploadResult | null>(null)

  async function onSubmit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault()
    if (!file) return
    const form = e.currentTarget
    setBusy(true)
    setResult(null)
    try {
      const r = await api.uploadDocument(file, type)
      setResult(r)
      if (r.kind === 'uploaded') {
        form.reset()
        setFile(null)
        onUploaded()
      }
    } catch (err) {
      setResult({ kind: 'failed', title: err instanceof Error ? err.message : 'Upload failed' })
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="rounded-xl border border-slate-200 bg-white p-5">
      <form onSubmit={onSubmit} className="flex flex-wrap items-end gap-4">
        <label className="block min-w-64 flex-1">
          <span className="text-sm font-medium text-slate-700">File (.pdf, .docx, .txt, .md, max 20 MB)</span>
          <input type="file" accept=".pdf,.docx,.txt,.md"
            onChange={(e) => { setFile(e.target.files?.[0] ?? null); setResult(null) }}
            className="mt-1 block w-full text-sm file:mr-3 file:rounded-md file:border-0 file:bg-slate-100 file:px-3 file:py-2" />
        </label>
        <label className="block">
          <span className="text-sm font-medium text-slate-700">Type</span>
          <select value={type} onChange={(e) => setType(e.target.value as DocumentType)}
            className="mt-1 block rounded-md border border-slate-300 bg-white px-3 py-2 text-sm">
            {TYPES.map((t) => <option key={t} value={t}>{documentTypeLabels[t]}</option>)}
          </select>
        </label>
        <button type="submit" disabled={!file || busy}
          className="rounded-md bg-teal-700 px-4 py-2 text-sm font-medium text-white hover:bg-teal-800 disabled:opacity-50">
          {busy ? 'Uploading…' : 'Upload'}
        </button>
      </form>
      {result?.kind === 'uploaded' && (
        <p className="mt-3 text-sm text-emerald-800">Uploaded {result.document.fileName}. It will be ready to search in a moment.</p>
      )}
      {result?.kind === 'duplicate' && <p className="mt-3 text-sm text-amber-800">{result.title}</p>}
      {result?.kind === 'failed' && <p className="mt-3 text-sm text-red-700">{result.title}</p>}
    </section>
  )
}

function DocumentRow({ doc, canManage, open, onToggle, onChanged }: {
  doc: DocumentInfo; canManage: boolean; open: boolean; onToggle: () => void; onChanged: () => void
}) {
  const [actionError, setActionError] = useState<string | null>(null)

  async function run(action: () => Promise<void>) {
    setActionError(null)
    try {
      await action()
    } catch (e) {
      setActionError(e instanceof Error ? e.message : 'Action failed')
    }
  }

  return (
    <>
      <tr className="border-t border-slate-100 align-top">
        <td className="px-5 py-2">
          <button onClick={onToggle} disabled={doc.status !== 'Ready'} aria-expanded={open}
            className="text-left font-medium text-teal-800 hover:underline disabled:text-slate-800 disabled:no-underline">
            {doc.fileName}
          </button>
          {doc.status === 'Failed' && doc.processingError && <p className="mt-1 text-xs text-red-700">{doc.processingError}</p>}
          {actionError && <p className="mt-1 text-xs text-red-700">{actionError}</p>}
        </td>
        <td className="whitespace-nowrap px-5 py-2">{documentTypeLabels[doc.documentType]}</td>
        <td className="px-5 py-2">
          <span className={`rounded-full px-2 py-0.5 text-xs font-medium ${statusStyle[doc.status]}`}>{statusLabel[doc.status]}</span>
        </td>
        <td className="px-5 py-2 text-right tabular-nums">{doc.status === 'Ready' ? doc.chunkCount : '—'}</td>
        <td className="whitespace-nowrap px-5 py-2 text-right tabular-nums">{formatSize(doc.sizeBytes)}</td>
        <td className="whitespace-nowrap px-5 py-2">{new Date(doc.createdAt).toLocaleString('en-MY')}</td>
        <td className="whitespace-nowrap px-5 py-2 text-right">
          <button onClick={() => void run(() => api.downloadDocument(doc))} className="text-teal-800 hover:underline">Download</button>
          {canManage && (doc.status === 'Failed' || doc.status === 'Ready') && (
            <button onClick={() => void run(async () => { await api.reprocessDocument(doc.id); onChanged() })}
              className="ml-3 text-slate-600 hover:underline">Reprocess</button>
          )}
        </td>
      </tr>
      {open && (
        <tr className="border-t border-slate-100 bg-slate-50">
          <td colSpan={7} className="px-5 py-3"><ChunkList id={doc.id} /></td>
        </tr>
      )}
    </>
  )
}

/** The passages that search will see, to check what was extracted from the file. */
function ChunkList({ id }: { id: string }) {
  const chunks = useApi(() => api.documentChunks(id), [id])
  if (chunks.error) return <p className="text-sm text-red-700">{chunks.error}</p>
  if (!chunks.data) return <p className="text-sm text-slate-500">Loading passages…</p>
  return (
    <ol className="max-h-96 space-y-3 overflow-y-auto">
      {chunks.data.map((c) => (
        <li key={c.index} className="rounded-md border border-slate-200 bg-white p-3">
          <div className="mb-1 text-xs text-slate-500">
            #{c.index + 1}
            {c.sectionTitle && <> · {c.sectionTitle}</>}
            {c.pageNumber != null && <> · page {c.pageNumber}</>}
          </div>
          <p className="whitespace-pre-wrap text-sm text-slate-800">{c.text}</p>
        </li>
      ))}
    </ol>
  )
}
