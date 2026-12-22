import { useState, type FormEvent, type ReactNode } from 'react'
import { Link, useParams } from 'react-router-dom'
import { useApi } from '../../hooks/useApi'
import { ApiError, api } from '../../services/api'
import type { CitedStatement, InvestigationAnalysis, InvestigationDetails, TransactionFacts } from '../../types/api'
import { formatDate, formatMoney } from '../../utils/format'
import { useAuth } from '../auth/AuthContext'
import { exceptionLabels } from '../reconciliation/labels'
import {
  actionLabels,
  analysisStatusLabels,
  assessmentLabels,
  investigationStatusClass,
  partLabels,
  signalLabels,
} from './labels'

export function InvestigationPage() {
  const { id = '' } = useParams()
  const { user } = useAuth()
  const { data: inv, error, reload } = useApi(() => api.investigation(id), [id])
  const canAnalyze = user?.role === 'FinanceOfficer' && inv?.status !== 'Resolved'

  if (error) return <p className="rounded-md bg-red-50 px-3 py-2 text-sm text-red-700">{error}</p>
  if (!inv) return <p className="text-sm text-slate-500">Loading…</p>

  return (
    <div className="space-y-6">
      <div>
        <Link to={`/reconciliation/${inv.runId}?tab=exceptions`} className="text-sm text-teal-800 hover:underline">
          ← Back to the run's exceptions
        </Link>
        <div className="mt-1 flex flex-wrap items-center gap-3">
          <h1 className="text-2xl font-bold">Investigation</h1>
          <span className={`rounded-full px-2 py-0.5 text-xs font-medium ${investigationStatusClass[inv.status]}`}>{inv.status}</span>
        </div>
        <p className="text-sm text-slate-500">
          Opened {new Date(inv.createdAt).toLocaleString('en-MY')}. Facts and candidates below come from the database and
          the matching rules. The AI analysis explains; it never confirms a match, changes a balance or posts an entry.
        </p>
      </div>

      <Facts inv={inv} />
      <Candidates inv={inv} />
      <AnalysisPanel inv={inv} canAnalyze={canAnalyze} onAnalyzed={reload} />
    </div>
  )
}

function Amount({ n }: { n: number }) {
  return <span className={`tabular-nums ${n < 0 ? 'text-red-700' : 'text-emerald-700'}`}>{formatMoney(n)}</span>
}

function Tx({ t }: { t: TransactionFacts }) {
  return (
    <div>
      <div className="text-xs text-slate-400">
        {formatDate(t.date)} · row {t.sourceRowNumber ?? '—'}
        {t.voucherNo && <> · <span className="font-mono">{t.voucherNo}</span></>}
      </div>
      <div>{t.description}</div>
      {t.reference && <div className="font-mono text-xs text-slate-500">{t.reference}</div>}
    </div>
  )
}

function Facts({ inv }: { inv: InvestigationDetails }) {
  const e = inv.exception
  return (
    <section className="grid gap-4 md:grid-cols-2">
      <div className="rounded-xl border border-slate-200 bg-white p-4">
        <h2 className="mb-2 text-sm font-semibold text-slate-700">Bank transaction</h2>
        <div className="flex items-start justify-between gap-4 text-sm">
          <Tx t={inv.bankTransaction} />
          <span className="whitespace-nowrap text-lg font-semibold"><Amount n={inv.bankTransaction.amount} /></span>
        </div>
      </div>
      <div className="rounded-xl border border-slate-200 bg-white p-4">
        <h2 className="mb-2 text-sm font-semibold text-slate-700">Rule-based classification</h2>
        {e ? (
          <div className="space-y-1 text-sm">
            <div className="font-medium">{exceptionLabels[e.type].label}</div>
            <div className="text-slate-600">{e.reason}</div>
            {e.amountDifference !== null && (
              <div className="text-xs text-slate-500">Amount difference: <span className="tabular-nums">{formatMoney(e.amountDifference)}</span></div>
            )}
          </div>
        ) : (
          <p className="text-sm text-slate-500">This transaction is no longer an exception in its run (it may have been matched since).</p>
        )}
      </div>
    </section>
  )
}

function Candidates({ inv }: { inv: InvestigationDetails }) {
  return (
    <section className="rounded-xl border border-slate-200 bg-white">
      <div className="border-b border-slate-100 px-4 py-3">
        <h2 className="text-sm font-semibold text-slate-700">Candidate cashbook records</h2>
        <p className="text-xs text-slate-500">
          Unmatched cashbook records on the same side within 14 days that share the amount, a reference or the name. Signals are
          computed by the system, not by AI.
        </p>
      </div>
      {inv.candidates.length === 0 ? (
        <p className="px-4 py-3 text-sm text-slate-500">No candidate records found.</p>
      ) : (
        <table className="w-full text-sm">
          <thead className="bg-slate-50 text-left text-slate-500">
            <tr>
              <th className="px-4 py-2">Cashbook record</th>
              <th className="px-4 py-2 text-right">Amount</th>
              <th className="px-4 py-2 text-right">Difference</th>
              <th className="px-4 py-2">Signals</th>
            </tr>
          </thead>
          <tbody>
            {inv.candidates.map(({ record, facts }) => (
              <tr key={record.id} className="border-t border-slate-100 align-top">
                <td className="px-4 py-2"><Tx t={record} /></td>
                <td className="whitespace-nowrap px-4 py-2 text-right"><Amount n={record.amount} /></td>
                <td className="whitespace-nowrap px-4 py-2 text-right text-xs text-slate-600">
                  <div className="tabular-nums">{facts.amountEqual ? 'none' : formatMoney(facts.amountDifference)}</div>
                  <div>{facts.dateDifferenceDays === 0 ? 'same day' : `${facts.dateDifferenceDays} day(s)`}</div>
                </td>
                <td className="px-4 py-2">
                  <div className="flex flex-wrap gap-1">
                    {facts.signals.map((s) => (
                      <span key={s} className="rounded bg-slate-100 px-1.5 py-0.5 text-xs text-slate-700">{signalLabels[s]}</span>
                    ))}
                  </div>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  )
}

function AnalysisPanel(props: { inv: InvestigationDetails; canAnalyze: boolean; onAnalyzed: () => void }) {
  const { inv, canAnalyze } = props
  const [question, setQuestion] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [fresh, setFresh] = useState<InvestigationAnalysis | null>(null)
  const analysis = fresh ?? inv.latestAnalysis

  async function analyze(e: FormEvent) {
    e.preventDefault()
    if (busy) return
    setBusy(true)
    setError(null)
    try {
      setFresh(await api.analyzeInvestigation(inv.id, question))
      props.onAnalyzed()
    } catch (err) {
      if (err instanceof ApiError && err.status === 504) {
        // The proxy gave up waiting; the backend may still finish and store the analysis.
        setError('The analysis is taking longer than expected and may still finish. Reload this page in a minute.')
      } else {
        const detail = err instanceof ApiError ? (err.body?.detail as string | undefined) : undefined
        setError([err instanceof Error ? err.message : 'The analysis failed.', detail].filter(Boolean).join(' '))
      }
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="space-y-4">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <h2 className="text-lg font-semibold">AI analysis</h2>
        {inv.analysisCount > 0 && (
          <span className="text-xs text-slate-500">{inv.analysisCount} analysis run(s) kept in the record</span>
        )}
      </div>

      {canAnalyze && (
        <form onSubmit={analyze} className="space-y-3 rounded-xl border border-slate-200 bg-white p-4">
          <textarea value={question} onChange={(e) => setQuestion(e.target.value)} maxLength={1000} rows={2}
            aria-label="Question (optional)"
            placeholder="Optional question, e.g. Is the candidate record the same payment? Was a similar case handled before?"
            className="w-full rounded-md border border-slate-300 px-3 py-2 text-sm" />
          <div className="flex items-center gap-3">
            <button type="submit" disabled={busy}
              className="rounded-md bg-teal-700 px-4 py-2 text-sm font-medium text-white hover:bg-teal-800 disabled:opacity-50">
              {busy ? 'Analysing…' : analysis ? 'Analyse again' : 'Analyse with AI'}
            </button>
            {busy && <span className="text-sm text-slate-500">Searching policies, past cases and documents… this can take a minute or two.</span>}
          </div>
        </form>
      )}
      {error && <p className="rounded-md bg-red-50 px-3 py-2 text-sm text-red-700">{error}</p>}
      {!analysis && !busy && (
        <p className="text-sm text-slate-500">
          {canAnalyze ? 'No analysis yet.' : 'No analysis yet. A finance officer can run one.'}
        </p>
      )}
      {analysis && <AnalysisView a={analysis} candidates={inv.candidates.map((c) => c.record)} />}
    </section>
  )
}

function Cites({ ids }: { ids: string[] }) {
  return (
    <>
      {ids.map((id) => (
        <a key={id} href={`#${id.startsWith('R') ? 'record' : 'source'}-${id}`}
          className={`ml-0.5 rounded px-1 text-xs font-medium hover:underline ${id.startsWith('R') ? 'bg-sky-50 text-sky-800' : 'bg-slate-100 text-teal-800'}`}>
          {id}
        </a>
      ))}
    </>
  )
}

function Statement({ s }: { s: CitedStatement }) {
  return <>{s.statement} <Cites ids={s.sourceIds} /></>
}

function AnalysisView({ a, candidates }: { a: InvestigationAnalysis; candidates: TransactionFacts[] }) {
  const status = analysisStatusLabels[a.status]
  const candidateById = new Map(candidates.map((c) => [c.id, c]))
  return (
    <div className="space-y-4">
      <div className="space-y-4 rounded-xl border border-slate-200 bg-white p-4">
        <div className="flex flex-wrap items-center gap-2 text-xs">
          <span className={`rounded-full px-2 py-0.5 font-medium ${status.tone}`}>{status.text}</span>
          <span className="text-slate-500">
            {new Date(a.analyzedAt).toLocaleString('en-MY')} · {a.model ?? a.provider} · prompt {a.promptVersion}
          </span>
        </div>
        {a.question && <p className="text-sm text-slate-500">Question: <span className="italic">{a.question}</span></p>}
        {a.summary && <p className="text-sm text-slate-800"><Statement s={a.summary} /></p>}

        {a.findings.length > 0 && (
          <Block title="Findings">
            <ul className="list-disc space-y-1 pl-5">{a.findings.map((f, i) => <li key={i}><Statement s={f} /></li>)}</ul>
          </Block>
        )}

        {a.candidateAssessments.length > 0 && (
          <Block title="Candidate records">
            <ul className="space-y-2">
              {a.candidateAssessments.map((c) => {
                const rec = candidateById.get(c.cashbookTransactionId)
                const label = assessmentLabels[c.assessment]
                return (
                  <li key={c.recordId}>
                    <span className={`mr-2 rounded-full px-2 py-0.5 text-xs font-medium ${label.tone}`}>{label.text}</span>
                    <span className="text-xs text-slate-500">{rec ? `${rec.voucherNo ?? rec.reference ?? rec.description}` : c.recordId}</span>
                    <div className="mt-0.5"><Statement s={c} /></div>
                  </li>
                )
              })}
            </ul>
          </Block>
        )}

        {a.conflicts.length > 0 && (
          <Block title="Conflicts in the evidence" tone="text-red-800">
            <ul className="list-disc space-y-1 pl-5">{a.conflicts.map((f, i) => <li key={i}><Statement s={f} /></li>)}</ul>
          </Block>
        )}

        {a.limitations.length > 0 && (
          <Block title="Missing or limited evidence" tone="text-amber-800">
            <ul className="list-disc space-y-1 pl-5">{a.limitations.map((l, i) => <li key={i}>{l}</li>)}</ul>
          </Block>
        )}

        <div className="rounded-lg border border-slate-200 bg-slate-50 p-3 text-sm">
          <div className="text-xs font-semibold uppercase tracking-wide text-slate-500">Suggested next step</div>
          <div className="font-medium text-slate-900">{actionLabels[a.suggestedAction]}</div>
          {a.actionReason && <div className="mt-1 text-slate-700"><Statement s={a.actionReason} /></div>}
        </div>

        <p className="rounded-md bg-amber-50 px-3 py-2 text-xs text-amber-900">
          Requires human review. Check the cited records and passages before acting. Matches, adjustments and approvals are
          decisions for an authorised person, not for the AI.
        </p>

        {a.notes.map((n) => <p key={n} className="text-xs text-slate-500">Note: {n}</p>)}
        {a.removed.length > 0 && (
          <details className="text-xs text-slate-500">
            <summary className="cursor-pointer">{a.removed.length} statement(s) removed by the evidence checks</summary>
            <ul className="mt-2 space-y-1">
              {a.removed.map((r, i) => (
                <li key={i}>
                  <span className="font-medium">{partLabels[r.part] ?? r.part}:</span>{' '}
                  <span className="line-through">{r.statement}</span> ({r.reason})
                </li>
              ))}
            </ul>
          </details>
        )}
      </div>

      <section className="space-y-2">
        <h3 className="text-sm font-semibold text-slate-700">Records given to the model (from the database)</h3>
        {a.records.map((r) => (
          <div key={r.id} id={`record-${r.id}`} className="rounded-xl border border-sky-200 bg-white p-3 text-sm target:ring-2 target:ring-sky-400">
            <span className="mr-2 text-xs font-semibold text-sky-800">{r.id}</span>
            <span className="text-slate-800">{r.text}</span>
          </div>
        ))}
      </section>

      {a.sources.length > 0 && (
        <section className="space-y-2">
          <h3 className="text-sm font-semibold text-slate-700">Documents given to the model</h3>
          {a.sources.map((s) => (
            <div key={s.id} id={`source-${s.id}`}
              className={`rounded-xl border bg-white p-3 text-sm target:ring-2 target:ring-teal-400 ${s.cited ? 'border-teal-300' : 'border-slate-200 opacity-75'}`}>
              <div className="mb-1 flex flex-wrap gap-2 text-xs text-slate-500">
                <span className="font-semibold text-slate-700">{s.id}</span>
                <cite className="not-italic">{s.citation}</cite>
                {!s.cited && <span>(not cited)</span>}
              </div>
              <p className="whitespace-pre-wrap text-slate-800">{s.text}</p>
            </div>
          ))}
        </section>
      )}
    </div>
  )
}

function Block({ title, tone = 'text-slate-700', children }: { title: string; tone?: string; children: ReactNode }) {
  return (
    <div className="text-sm text-slate-800">
      <h4 className={`mb-1 text-xs font-semibold uppercase tracking-wide ${tone}`}>{title}</h4>
      {children}
    </div>
  )
}
