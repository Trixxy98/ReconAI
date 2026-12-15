import { useState, type FormEvent } from 'react'
import { api } from '../../services/api'
import type { AnswerStatus, DocumentType, PolicyAnswer } from '../../types/api'

const SCOPES: { label: string; types?: DocumentType[] }[] = [
  { label: 'Policies and past cases', types: ['Policy', 'HistoricalCase'] },
  { label: 'Policies only', types: ['Policy'] },
  { label: 'All documents' },
]

const EXAMPLES = [
  'Who must approve an adjustment above RM5,000?',
  'Bagaimana caj bank direkodkan dalam buku tunai?',
  'How was an unidentified bank credit handled in the past?',
]

const STATUS: Record<AnswerStatus, { text: string; tone: string }> = {
  answered: { text: 'Answered from your documents', tone: 'bg-teal-50 text-teal-800' },
  insufficient_evidence: { text: 'Not enough evidence in your documents', tone: 'bg-amber-50 text-amber-800' },
  no_evidence: { text: 'No matching documents', tone: 'bg-amber-50 text-amber-800' },
  refused: { text: 'The model declined to answer', tone: 'bg-red-50 text-red-700' },
  invalid_output: { text: 'The model gave an unusable answer; nothing is shown. Try again.', tone: 'bg-red-50 text-red-700' },
}

export function AskPage() {
  const [question, setQuestion] = useState('')
  const [scope, setScope] = useState(0)
  const [answer, setAnswer] = useState<PolicyAnswer | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  async function ask(e?: FormEvent, q = question) {
    e?.preventDefault()
    if (q.trim().length < 3 || busy) return
    setBusy(true)
    setError(null)
    setAnswer(null)
    try {
      setAnswer(await api.askPolicy(q.trim(), SCOPES[scope].types))
    } catch (err) {
      setError(err instanceof Error ? err.message : 'The assistant is not available.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold">Ask about policies</h1>
        <p className="text-sm text-slate-500">
          Answers are written by an AI model from your organisation's documents only. Every statement links to the passage
          it comes from. The assistant explains; it does not match records, change balances or approve anything.
        </p>
      </div>

      <form onSubmit={ask} className="space-y-3 rounded-xl border border-slate-200 bg-white p-4">
        <textarea value={question} onChange={(e) => setQuestion(e.target.value)} maxLength={1000} rows={2}
          aria-label="Question" placeholder="e.g. Who must approve an adjustment above RM5,000?"
          className="w-full rounded-md border border-slate-300 px-3 py-2 text-sm" />
        <div className="flex flex-wrap items-center gap-3">
          <select aria-label="Documents to use" value={scope} onChange={(e) => setScope(Number(e.target.value))}
            className="rounded-md border border-slate-300 bg-white px-2 py-2 text-sm">
            {SCOPES.map((s, i) => <option key={s.label} value={i}>{s.label}</option>)}
          </select>
          <button type="submit" disabled={busy || question.trim().length < 3}
            className="rounded-md bg-teal-700 px-4 py-2 text-sm font-medium text-white hover:bg-teal-800 disabled:opacity-50">
            {busy ? 'Thinking…' : 'Ask'}
          </button>
          {!answer && !busy && (
            <span className="text-xs text-slate-500">
              Try:{' '}
              {EXAMPLES.map((ex, i) => (
                <span key={ex}>
                  {i > 0 && ' · '}
                  <button type="button" className="text-teal-800 hover:underline" onClick={() => { setQuestion(ex); void ask(undefined, ex) }}>{ex}</button>
                </span>
              ))}
            </span>
          )}
        </div>
      </form>

      {busy && <p className="text-sm text-slate-500">Searching your documents and writing an answer… this can take up to a minute.</p>}
      {error && <p className="rounded-md bg-red-50 px-3 py-2 text-sm text-red-700">{error}</p>}
      {answer && <AnswerView answer={answer} />}
    </div>
  )
}

function AnswerView({ answer: a }: { answer: PolicyAnswer }) {
  const status = STATUS[a.status]
  return (
    <div className="space-y-4">
      <section className="space-y-3 rounded-xl border border-slate-200 bg-white p-4">
        <div className="flex flex-wrap items-center gap-2 text-xs">
          <span className={`rounded-full px-2 py-0.5 font-medium ${status.tone}`}>{status.text}</span>
          <span className="text-slate-500">Model: {a.model ?? a.provider} · prompt {a.promptVersion}</span>
        </div>
        {a.claims.length > 0 && (
          <ul className="list-disc space-y-2 pl-5 text-sm text-slate-800">
            {a.claims.map((c, i) => (
              <li key={i}>
                {c.statement}{' '}
                {c.sourceIds.map((id) => (
                  <a key={id} href={`#source-${id}`} className="ml-0.5 rounded bg-slate-100 px-1 text-xs font-medium text-teal-800 hover:bg-teal-50">{id}</a>
                ))}
              </li>
            ))}
          </ul>
        )}
        {a.missing && <p className="text-sm text-slate-600"><span className="font-medium">Not covered by the documents:</span> {a.missing}</p>}
        <p className="rounded-md bg-slate-50 px-3 py-2 text-xs text-slate-600">
          Check the cited passages before acting. Any reconciliation decision stays with an authorised person.
        </p>
        {a.rejectedClaims.length > 0 && (
          <details className="text-xs text-slate-500">
            <summary className="cursor-pointer">{a.rejectedClaims.length} statement(s) removed by the evidence checks</summary>
            <ul className="mt-2 space-y-1">
              {a.rejectedClaims.map((r, i) => <li key={i}><span className="line-through">{r.statement}</span> ({r.reason})</li>)}
            </ul>
          </details>
        )}
      </section>

      {a.sources.length > 0 && (
        <section className="space-y-2">
          <h2 className="text-sm font-semibold text-slate-700">Sources given to the model</h2>
          {a.sources.map((s) => (
            <div key={s.id} id={`source-${s.id}`}
              className={`rounded-xl border bg-white p-3 text-sm ${s.cited ? 'border-teal-300' : 'border-slate-200 opacity-75'}`}>
              <div className="mb-1 flex flex-wrap gap-2 text-xs text-slate-500">
                <span className="font-semibold text-slate-700">{s.id}</span>
                <cite className="not-italic">{s.citation}</cite>
                {!s.cited && <span>(not cited)</span>}
                {s.truncated && <span>(shortened)</span>}
              </div>
              <p className="whitespace-pre-wrap text-slate-800">{s.text}</p>
            </div>
          ))}
        </section>
      )}
    </div>
  )
}
