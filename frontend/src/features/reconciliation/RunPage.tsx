import { useState, type ReactNode } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { Pager } from '../../components/Pager'
import { useApi } from '../../hooks/useApi'
import { api } from '../../services/api'
import type { ExceptionType, Match, MatchMethod, MatchStatus, TransactionSource } from '../../types/api'
import { formatDate, formatMoney } from '../../utils/format'
import { useAuth } from '../auth/AuthContext'
import { exceptionLabels, ruleLabels, runStatusClass } from './labels'

const PAGE_SIZE = 50

export function RunPage() {
  const { id = '' } = useParams()
  const [params, setParams] = useSearchParams()
  const tab = params.get('tab') === 'exceptions' ? 'exceptions' : 'suggestions'
  const { data: run, error } = useApi(() => api.run(id), [id])

  /** Changes URL filters; any filter change goes back to page 1. */
  const update = (changes: Record<string, string | null>) => {
    const next = new URLSearchParams(params)
    for (const [k, v] of Object.entries(changes)) {
      if (v) next.set(k, v)
      else next.delete(k)
    }
    if (!('page' in changes)) next.delete('page')
    setParams(next, { replace: true })
  }

  if (error) return <p className="text-red-700">{error}</p>
  if (!run) return <p className="text-slate-500">Loading…</p>
  const superseded = run.status === 'Superseded'

  return (
    <div className="space-y-6">
      <div>
        <Link to="/reconciliation" className="text-sm text-teal-700 hover:underline">← All runs</Link>
        <div className="mt-1 flex flex-wrap items-center gap-3">
          <h1 className="text-2xl font-bold">Run {formatDate(run.periodStart)} – {formatDate(run.periodEnd)}</h1>
          <span className={`rounded-full px-2 py-0.5 text-xs font-medium ${runStatusClass[run.status]}`}>{run.status}</span>
        </div>
        <p className="text-sm text-slate-500">
          Started {new Date(run.createdAt).toLocaleString('en-MY')} · matching engine v{run.engineVersion}
          {run.status === 'Superseded' && ' · a newer run replaced the open suggestions of this run'}
        </p>
      </div>

      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <Card label="Suggested matches" value={run.suggested} sub={`${run.ambiguous} ambiguous`} />
        <Card label="Confirmed / rejected" value={run.matched} sub={`${run.rejected} rejected · ${run.superseded} superseded`} />
        {superseded ? (
          <>
            <Card label="Unmatched bank" value={null} sub="See the newer run" />
            <Card label="Unmatched cashbook" value={null} sub="See the newer run" />
          </>
        ) : (
          <>
            <Card label="Unmatched bank" value={run.unmatchedBank} sub={`of ${run.bankTransactions.toLocaleString()} · ${formatMoney(run.unmatchedBankAmount)}`} />
            <Card label="Unmatched cashbook" value={run.unmatchedCashbook} sub={`of ${run.cashbookTransactions.toLocaleString()} · ${formatMoney(run.unmatchedCashbookAmount)}`} />
          </>
        )}
      </div>

      <div className="flex gap-1 border-b border-slate-200 text-sm">
        {(['suggestions', 'exceptions'] as const).map((t) => (
          <button key={t} onClick={() => setParams(t === 'suggestions' ? {} : { tab: t }, { replace: true })}
            className={`-mb-px border-b-2 px-4 py-2 ${tab === t ? 'border-teal-700 font-semibold text-teal-800' : 'border-transparent text-slate-500 hover:text-slate-800'}`}>
            {t === 'suggestions' ? `Suggested matches (${run.suggested.toLocaleString()})` : `Exceptions (${(run.unmatchedBank + run.unmatchedCashbook).toLocaleString()})`}
          </button>
        ))}
      </div>

      {superseded && tab === 'exceptions'
        ? <p className="text-sm text-slate-500">This run was superseded; its exceptions are those of the newer run.</p>
        : tab === 'suggestions'
        ? <SuggestionsTab runId={id} byRule={run.byRule} status={superseded ? 'Superseded' : 'Suggested'} params={params} update={update} />
        : <ExceptionsTab runId={id} params={params} update={update} />}
    </div>
  )
}

interface TabProps {
  runId: string
  params: URLSearchParams
  update: (changes: Record<string, string | null>) => void
}

function SuggestionsTab({ runId, byRule, status, params, update }: TabProps & {
  byRule: { method: MatchMethod; count: number }[]
  status: MatchStatus
}) {
  const method = (params.get('method') as MatchMethod) || undefined
  const ambiguous = params.get('ambiguous') === 'true' ? true : undefined
  const page = Number(params.get('page') ?? 1)
  const { data, loading } = useApi(
    () => api.runMatches(runId, { status, method, ambiguous, page, pageSize: PAGE_SIZE }),
    [runId, status, method, ambiguous, page],
  )

  return (
    <section className="space-y-4">
      <p className="rounded-md bg-sky-50 px-4 py-2 text-sm text-sky-900">
        These are suggestions from deterministic rules, not decisions. The score measures how similar two records are; it is
        not an AI confidence. Approving and rejecting arrive in week 7.
      </p>

      <div className="flex flex-wrap items-center gap-2 text-sm">
        <Chip active={!method} onClick={() => update({ method: null })}>All rules</Chip>
        {byRule.map((r) => (
          <Chip key={r.method} active={method === r.method} onClick={() => update({ method: r.method })}>
            Rule {ruleLabels[r.method].no}: {ruleLabels[r.method].label} ({r.count.toLocaleString()})
          </Chip>
        ))}
        <label className="ml-auto flex items-center gap-2">
          <input type="checkbox" checked={!!ambiguous} onChange={(e) => update({ ambiguous: e.target.checked ? 'true' : null })} />
          Ambiguous only
        </label>
      </div>

      <div className="overflow-x-auto rounded-xl border border-slate-200 bg-white">
        {data && data.items.length === 0 && <p className="px-5 py-4 text-sm text-slate-500">No suggestions match these filters.</p>}
        {data && data.items.length > 0 && (
          <table className={`w-full text-sm ${loading ? 'opacity-60' : ''}`}>
            <thead className="bg-slate-50 text-left text-slate-500">
              <tr>
                <th className="px-4 py-2">Bank</th>
                <th className="px-4 py-2">Cashbook</th>
                <th className="px-4 py-2 text-right">Amount</th>
                <th className="px-4 py-2">Why</th>
              </tr>
            </thead>
            <tbody>
              {data.items.map((m) => <SuggestionRow key={m.id} m={m} />)}
            </tbody>
          </table>
        )}
        {data && <Pager page={data.page} pageSize={data.pageSize} total={data.total} onPage={(p) => update({ page: String(p) })} />}
      </div>
    </section>
  )
}

function SuggestionRow({ m }: { m: Match }) {
  const e = m.evidence
  return (
    <tr className={`border-t border-slate-100 align-top ${m.isAmbiguous ? 'bg-amber-50/60' : ''}`}>
      <td className="px-4 py-2">
        <Side date={m.bank.date} row={m.bank.sourceRowNumber} text={m.bank.description} reference={m.bank.reference} />
      </td>
      <td className="px-4 py-2">
        <Side date={m.cashbook.date} row={m.cashbook.sourceRowNumber} text={m.cashbook.description}
          reference={m.cashbook.reference} voucher={m.cashbook.voucherNo} />
      </td>
      <td className={`whitespace-nowrap px-4 py-2 text-right tabular-nums ${m.bank.amount < 0 ? 'text-red-700' : 'text-emerald-700'}`}>
        {formatMoney(m.bank.amount)}
      </td>
      <td className="px-4 py-2">
        <div className="flex items-center gap-2">
          <span className="font-medium">Rule {ruleLabels[m.method].no}</span>
          <ScoreBar score={m.score} />
        </div>
        {e && (
          <div className="mt-1 flex flex-wrap gap-1 text-xs">
            <Tag tone={e.dateDiffDays === 0 ? 'good' : 'neutral'}>
              {e.dateDiffDays === 0 ? 'same date' : `${Math.abs(e.dateDiffDays)} day(s) ${e.dateDiffDays > 0 ? 'later in bank' : 'earlier in bank'}`}
            </Tag>
            {e.referenceEqual && <Tag tone="good">reference equal</Tag>}
            {e.referenceSimilar && <Tag tone="neutral">reference similar</Tag>}
            {e.referenceConflict && <Tag tone="bad">references differ</Tag>}
            <Tag tone={e.descriptionSimilarity >= 0.5 ? 'good' : 'neutral'}>name {Math.round(e.descriptionSimilarity * 100)}%</Tag>
          </div>
        )}
        {m.isAmbiguous && (
          <div className="mt-1 text-xs font-medium text-amber-800">
            Ambiguous: {m.competingCandidates} other candidate(s) scored almost the same. Compare before deciding.
          </div>
        )}
      </td>
    </tr>
  )
}

const EXCEPTION_ORDER: { side: TransactionSource; type: ExceptionType }[] = [
  { side: 'Bank', type: 'AmountMismatch' },
  { side: 'Bank', type: 'BankCharge' },
  { side: 'Bank', type: 'MissingLedgerEntry' },
  { side: 'Cashbook', type: 'AmountMismatch' },
  { side: 'Cashbook', type: 'DuplicatePosting' },
  { side: 'Cashbook', type: 'OutstandingCheque' },
  { side: 'Cashbook', type: 'DepositInTransit' },
  { side: 'Cashbook', type: 'Unexplained' },
]

function ExceptionsTab({ runId, params, update }: TabProps) {
  const side = (params.get('side') as TransactionSource) || undefined
  const type = (params.get('type') as ExceptionType) || undefined
  const page = Number(params.get('page') ?? 1)
  const { data, loading } = useApi(
    () => api.runExceptions(runId, { side, type, page, pageSize: PAGE_SIZE }),
    [runId, side, type, page],
  )

  const { data: investigations } = useApi(() => api.investigations(runId), [runId])
  const openByTx = new Map((investigations ?? []).map((i) => [i.bankTransactionId, i.id]))
  const { user } = useAuth()
  const canInvestigate = user?.role === 'FinanceOfficer'

  const counts = data?.counts ?? []
  const countOf = (s: TransactionSource, t: ExceptionType) => counts.find((c) => c.side === s && c.type === t)

  return (
    <section className="space-y-4">
      <p className="rounded-md bg-sky-50 px-4 py-2 text-sm text-sky-900">
        Each unmatched transaction gets a type from deterministic rules. The type is a starting point for investigation,
        not a conclusion. Unmatched bank transactions can be investigated: candidate records, related policies and documents,
        and an AI explanation that a person reviews.
      </p>

      <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
        {EXCEPTION_ORDER.map(({ side: s, type: t }) => {
          const c = countOf(s, t)
          if (!c && t === 'Unexplained') return null
          const active = side === s && type === t
          return (
            <button key={`${s}-${t}`} onClick={() => update(active ? { side: null, type: null } : { side: s, type: t })}
              className={`rounded-xl border p-3 text-left ${active ? 'border-teal-600 bg-teal-50' : 'border-slate-200 bg-white hover:border-slate-300'}`}>
              <div className="text-xs uppercase tracking-wide text-slate-400">{s}</div>
              <div className="font-medium">{exceptionLabels[t].label}</div>
              <div className="text-xs text-slate-500">{exceptionLabels[t].hint}</div>
              <div className="mt-2 flex items-baseline justify-between tabular-nums">
                <span className="text-lg font-semibold">{(c?.count ?? 0).toLocaleString()}</span>
                <span className="text-xs text-slate-500">{formatMoney(c?.amount ?? 0)}</span>
              </div>
            </button>
          )
        })}
      </div>

      <div className="overflow-x-auto rounded-xl border border-slate-200 bg-white">
        {data && data.items.length === 0 && <p className="px-5 py-4 text-sm text-slate-500">No exceptions match these filters.</p>}
        {data && data.items.length > 0 && (
          <table className={`w-full text-sm ${loading ? 'opacity-60' : ''}`}>
            <thead className="bg-slate-50 text-left text-slate-500">
              <tr>
                <th className="px-4 py-2">Side</th>
                <th className="px-4 py-2">Transaction</th>
                <th className="px-4 py-2 text-right">Amount</th>
                <th className="px-4 py-2">Type and reason</th>
                <th className="px-4 py-2"><span className="sr-only">Investigation</span></th>
              </tr>
            </thead>
            <tbody>
              {data.items.map((x) => (
                <tr key={x.transactionId} className="border-t border-slate-100 align-top">
                  <td className="px-4 py-2 text-slate-500">{x.side}</td>
                  <td className="px-4 py-2">
                    <Side date={x.date} row={x.sourceRowNumber} text={x.description} reference={x.reference} voucher={x.voucherNo} />
                  </td>
                  <td className={`whitespace-nowrap px-4 py-2 text-right tabular-nums ${x.amount < 0 ? 'text-red-700' : 'text-emerald-700'}`}>
                    {formatMoney(x.amount)}
                  </td>
                  <td className="px-4 py-2">
                    <div className="font-medium">{exceptionLabels[x.type].label}</div>
                    <div className="text-xs text-slate-600">{x.reason}</div>
                    {x.counterpartRowNumber && (
                      <div className="text-xs text-slate-400">
                        Counterpart: {x.side === 'Bank' ? 'cashbook' : 'bank'} row {x.counterpartRowNumber}
                      </div>
                    )}
                  </td>
                  <td className="whitespace-nowrap px-4 py-2 text-right">
                    {x.side === 'Bank' && (openByTx.has(x.transactionId)
                      ? <Link to={`/investigations/${openByTx.get(x.transactionId)}`} className="text-sm text-teal-800 hover:underline">View investigation</Link>
                      : canInvestigate && <InvestigateButton runId={runId} transactionId={x.transactionId} />)}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
        {data && <Pager page={data.page} pageSize={data.pageSize} total={data.total} onPage={(p) => update({ page: String(p) })} />}
      </div>
    </section>
  )
}

function Card({ label, value, sub }: { label: string; value: number | null; sub: string }) {
  return (
    <div className="rounded-xl border border-slate-200 bg-white px-5 py-4">
      <div className="text-sm text-slate-500">{label}</div>
      <div className="text-2xl font-semibold tabular-nums">{value === null ? <span className="text-slate-300">—</span> : value.toLocaleString()}</div>
      <div className="text-xs text-slate-500">{sub}</div>
    </div>
  )
}

function Side(props: { date: string; row: number | null; text: string; reference: string | null; voucher?: string | null }) {
  return (
    <div>
      <div className="text-xs text-slate-400">
        {formatDate(props.date)} · row {props.row}
        {props.voucher && <> · <span className="font-mono">{props.voucher}</span></>}
      </div>
      <div>{props.text}</div>
      {props.reference && <div className="font-mono text-xs text-slate-500">{props.reference}</div>}
    </div>
  )
}

function ScoreBar({ score }: { score: number }) {
  return (
    <span className="flex items-center gap-1 text-xs tabular-nums text-slate-600" title="Deterministic matching score (0–1)">
      <span className="h-1.5 w-12 overflow-hidden rounded bg-slate-200">
        <span className="block h-full bg-teal-600" style={{ width: `${Math.round(score * 100)}%` }} />
      </span>
      {score.toFixed(2)}
    </span>
  )
}

function Tag({ tone, children }: { tone: 'good' | 'neutral' | 'bad'; children: ReactNode }) {
  const cls = tone === 'good' ? 'bg-emerald-50 text-emerald-800' : tone === 'bad' ? 'bg-red-50 text-red-800' : 'bg-slate-100 text-slate-600'
  return <span className={`rounded px-1.5 py-0.5 ${cls}`}>{children}</span>
}

function Chip({ active, onClick, children }: { active: boolean; onClick: () => void; children: ReactNode }) {
  return (
    <button onClick={onClick}
      className={`rounded-full border px-3 py-1 ${active ? 'border-teal-600 bg-teal-50 text-teal-800' : 'border-slate-300 bg-white text-slate-600 hover:border-slate-400'}`}>
      {children}
    </button>
  )
}

/** Opens (or reuses) the investigation for an unmatched bank transaction, then goes to its workspace. */
function InvestigateButton({ runId, transactionId }: { runId: string; transactionId: string }) {
  const navigate = useNavigate()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  async function open() {
    setBusy(true)
    setError(null)
    try {
      const { id } = await api.openInvestigation(runId, transactionId)
      navigate(`/investigations/${id}`)
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not open the investigation.')
      setBusy(false)
    }
  }
  return (
    <>
      <button type="button" onClick={open} disabled={busy}
        className="rounded-md border border-teal-700 px-2.5 py-1 text-sm text-teal-800 hover:bg-teal-50 disabled:opacity-50">
        {busy ? 'Opening…' : 'Investigate'}
      </button>
      {error && <div className="mt-1 max-w-48 whitespace-normal text-xs text-red-700">{error}</div>}
    </>
  )
}
