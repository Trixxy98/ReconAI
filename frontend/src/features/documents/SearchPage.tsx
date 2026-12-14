import { useState, type FormEvent, type ReactNode } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { useApi } from '../../hooks/useApi'
import { api } from '../../services/api'
import { documentTypeLabels, type DocumentType, type SearchResult } from '../../types/api'

const TYPES = Object.keys(documentTypeLabels) as DocumentType[]

const EXAMPLES = [
  'How are small bank service charges recorded?',
  'Bagaimana caj bank direkodkan dalam buku tunai?',
  'INV-2026-12522',
]

export function SearchPage() {
  const [params, setParams] = useSearchParams()
  const q = params.get('q') ?? ''
  const type = (params.get('type') as DocumentType | null) ?? ''
  const [draft, setDraft] = useState(q)

  const results = useApi(() => (q ? api.search(q, type ? [type] : undefined) : Promise.resolve(null)), [q, type])

  function submit(e?: FormEvent, query = draft) {
    e?.preventDefault()
    const next = new URLSearchParams(params)
    if (query.trim()) next.set('q', query.trim())
    else next.delete('q')
    setParams(next)
  }

  function setType(value: string) {
    const next = new URLSearchParams(params)
    if (value) next.set('type', value)
    else next.delete('type')
    setParams(next)
  }

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold">Search evidence</h1>
        <p className="text-sm text-slate-500">
          Ask in English or Malay, or paste an invoice or voucher number. Results are passages from your organisation's
          documents, each with its source. Search runs on this server.
        </p>
      </div>

      <form onSubmit={submit} className="flex flex-wrap gap-3 rounded-xl border border-slate-200 bg-white p-4">
        <label className="min-w-72 flex-1">
          <span className="sr-only">Question</span>
          <input value={draft} onChange={(e) => setDraft(e.target.value)} maxLength={500} placeholder="e.g. Who approves an adjustment above RM5,000?"
            className="w-full rounded-md border border-slate-300 px-3 py-2 text-sm" />
        </label>
        <select aria-label="Document type" value={type} onChange={(e) => setType(e.target.value)}
          className="rounded-md border border-slate-300 bg-white px-2 py-2 text-sm">
          <option value="">All types</option>
          {TYPES.map((t) => <option key={t} value={t}>{documentTypeLabels[t]}</option>)}
        </select>
        <button type="submit" disabled={draft.trim().length < 2}
          className="rounded-md bg-teal-700 px-4 py-2 text-sm font-medium text-white hover:bg-teal-800 disabled:opacity-50">
          Search
        </button>
      </form>

      {!q && (
        <div className="text-sm text-slate-600">
          Try:{' '}
          {EXAMPLES.map((ex, i) => (
            <span key={ex}>
              {i > 0 && ' · '}
              <button className="text-teal-800 hover:underline" onClick={() => { setDraft(ex); submit(undefined, ex) }}>{ex}</button>
            </span>
          ))}
        </div>
      )}

      {q && results.loading && <p className="text-sm text-slate-500">Searching… (ranking takes a second or two)</p>}
      {results.error && <p className="rounded-md bg-red-50 px-3 py-2 text-sm text-red-700">{results.error}</p>}
      {q && !results.loading && results.data && (
        results.data.results.length === 0
          ? <p className="text-sm text-slate-500">No passages found. Check that the documents are processed (status Ready).</p>
          : (
            <ol className="space-y-3">
              {results.data.results.map((r, i) => <ResultCard key={r.chunkId} rank={i + 1} result={r} />)}
            </ol>
          )
      )}
    </div>
  )
}

function ResultCard({ rank, result: r }: { rank: number; result: SearchResult }) {
  return (
    <li className="rounded-xl border border-slate-200 bg-white p-4">
      <div className="mb-2 flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-slate-500">
        <span className="font-semibold text-slate-700">{rank}.</span>
        <span className="rounded-full bg-slate-100 px-2 py-0.5 text-slate-700">{documentTypeLabels[r.documentType]}</span>
        <cite className="not-italic text-slate-700">{r.citation}</cite>
        <span className="ml-auto" title="How closely the passage matches the question. It is not a confidence in any conclusion.">
          {r.relevance != null && <>Match {Math.round(r.relevance * 100)}% · </>}
          found by {[r.foundByMeaning && 'meaning', r.foundByKeyword && 'keywords'].filter(Boolean).join(' and ')}
        </span>
      </div>
      <p className="whitespace-pre-wrap text-sm text-slate-800">{highlight(r.text, r.matchedTerms)}</p>
      <div className="mt-2 text-xs">
        <Link to={`/documents?doc=${r.documentId}`} className="text-teal-800 hover:underline">Open document passages</Link>
      </div>
    </li>
  )
}

/** Marks words that the keyword search matched. Terms are normalised lexemes, so only plain words are marked. */
function highlight(text: string, terms: string[]): ReactNode {
  const words = terms.filter((t) => /^[\p{L}\p{N}]{2,}$/u.test(t))
  if (words.length === 0) return text
  const pattern = new RegExp(`(?<![\\p{L}\\p{N}])(${words.map((w) => w.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('|')})(?![\\p{L}\\p{N}])`, 'giu')
  return text.split(pattern).map((part, i) =>
    i % 2 === 1 ? <mark key={i} className="rounded bg-amber-100 px-0.5">{part}</mark> : part)
}
