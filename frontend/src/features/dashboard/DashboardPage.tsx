import { useState } from 'react'
import { Link } from 'react-router-dom'
import { BankAccountSelect } from '../../components/BankAccountSelect'
import { HBarList } from '../../components/HBarList'
import { useApi } from '../../hooks/useApi'
import { api } from '../../services/api'
import { formatDate, formatMoney } from '../../utils/format'
import { exceptionLabels, ruleLabels } from '../reconciliation/labels'

export function DashboardPage() {
  const [accountId, setAccountId] = useState('')
  const { data, error } = useApi(() => (accountId ? api.dashboard(accountId) : Promise.resolve(null)), [accountId])
  const run = data?.latestRun ?? null
  const bankImport = data?.imports.find((i) => i.source === 'Bank')
  const cashImport = data?.imports.find((i) => i.source === 'Cashbook')

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-end justify-between gap-4">
        <div>
          <h1 className="text-2xl font-bold">Dashboard</h1>
          <p className="text-sm text-slate-500">Figures from the latest completed reconciliation run, computed by the database.</p>
        </div>
        <div className="w-full sm:w-96">
          <BankAccountSelect value={accountId} onChange={setAccountId} />
        </div>
      </div>

      {error && <p className="text-sm text-red-700">{error}</p>}

      {data && (
        <section className="grid gap-4 sm:grid-cols-2">
          <ImportTile title="Bank statement" t={bankImport} />
          <ImportTile title="Cashbook" t={cashImport} />
        </section>
      )}

      {data && !run && (
        <p className="rounded-xl border border-slate-200 bg-white p-5 text-sm text-slate-600">
          No completed reconciliation run for this account yet. <Link to="/reconciliation" className="text-teal-700 hover:underline">Start one</Link>.
        </p>
      )}

      {run && (
        <>
          <section className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
            <div className="rounded-xl border border-slate-200 bg-white px-5 py-4">
              <div className="text-sm text-slate-500">Bank transactions accounted for</div>
              <div className="text-3xl font-semibold tabular-nums">
                {data!.bankAccountedForRate === null ? '—' : `${(data!.bankAccountedForRate * 100).toFixed(1)}%`}
              </div>
              <div className="text-xs text-slate-500">
                {(run.bankTransactions - run.unmatchedBank).toLocaleString()} of {run.bankTransactions.toLocaleString()} suggested or confirmed
              </div>
            </div>
            <Tile label="Awaiting review" value={run.suggested.toLocaleString()} sub={`${run.ambiguous} ambiguous · ${run.matched} confirmed`} />
            <Tile label="Unmatched bank" value={formatMoney(run.unmatchedBankAmount)} sub={`net of ${run.unmatchedBank.toLocaleString()} transactions (in − out)`} />
            <Tile label="Unmatched cashbook" value={formatMoney(run.unmatchedCashbookAmount)} sub={`net of ${run.unmatchedCashbook.toLocaleString()} transactions (in − out)`} />
          </section>

          <div className="grid gap-6 lg:grid-cols-2">
            <section className="rounded-xl border border-slate-200 bg-white p-5">
              <h2 className="font-semibold">Suggested matches by rule</h2>
              <p className="mb-4 text-xs text-slate-500">Count of suggestions per matching rule (proposal section 12)</p>
              <HBarList unit="suggestions" bars={run.byRule.map((r) => ({
                key: r.method,
                label: `Rule ${ruleLabels[r.method].no}: ${ruleLabels[r.method].label}`,
                value: r.count,
                to: `/reconciliation/${run.id}?method=${r.method}`,
              }))} />
            </section>

            <section className="rounded-xl border border-slate-200 bg-white p-5">
              <h2 className="font-semibold">Exceptions by type</h2>
              <p className="mb-4 text-xs text-slate-500">Count of unmatched transactions; net amount on hover</p>
              <HBarList unit="transactions" bars={data!.exceptions.map((e) => ({
                key: `${e.side}-${e.type}`,
                label: `${e.side === 'Bank' ? 'Bank' : 'Cashbook'} · ${exceptionLabels[e.type].label}`,
                value: e.count,
                hint: `net ${formatMoney(e.amount)}`,
                to: `/reconciliation/${run.id}?tab=exceptions&side=${e.side}&type=${e.type}`,
              }))} />
            </section>
          </div>

          <p className="text-sm text-slate-500">
            Run of {formatDate(run.periodStart)} – {formatDate(run.periodEnd)}, started {new Date(run.createdAt).toLocaleString('en-MY')}.{' '}
            <Link to={`/reconciliation/${run.id}`} className="text-teal-700 hover:underline">Open the run</Link>
          </p>
        </>
      )}
    </div>
  )
}

function Tile({ label, value, sub }: { label: string; value: string; sub: string }) {
  return (
    <div className="rounded-xl border border-slate-200 bg-white px-5 py-4">
      <div className="text-sm text-slate-500">{label}</div>
      <div className="text-2xl font-semibold tabular-nums">{value}</div>
      <div className="text-xs text-slate-500">{sub}</div>
    </div>
  )
}

function ImportTile({ title, t }: { title: string; t?: { files: number; rows: number; periodStart: string | null; periodEnd: string | null } }) {
  return (
    <div className="rounded-xl border border-slate-200 bg-white px-5 py-4">
      <div className="text-sm text-slate-500">{title} imported</div>
      {t ? (
        <>
          <div className="text-xl font-semibold tabular-nums">{t.rows.toLocaleString()} rows</div>
          <div className="text-xs text-slate-500">
            {t.files} file(s) · {formatDate(t.periodStart)} – {formatDate(t.periodEnd)}
          </div>
        </>
      ) : (
        <div className="text-sm text-slate-500">Nothing yet. <Link to="/imports" className="text-teal-700 hover:underline">Import a file</Link></div>
      )}
    </div>
  )
}
