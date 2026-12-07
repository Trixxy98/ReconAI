import { useState, type FormEvent } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { BankAccountSelect } from '../../components/BankAccountSelect'
import { useApi } from '../../hooks/useApi'
import { ApiError, api } from '../../services/api'
import { formatDate, formatMoney } from '../../utils/format'
import { useAuth } from '../auth/AuthContext'
import { runStatusClass } from './labels'

export function ReconciliationPage() {
  const { user } = useAuth()
  const canRun = user?.role === 'FinanceOfficer'
  const navigate = useNavigate()

  const [accountId, setAccountId] = useState('')
  const [period, setPeriod] = useState<{ account: string; start: string; end: string } | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const runs = useApi(() => (accountId ? api.runs(accountId) : Promise.resolve([])), [accountId])
  const batches = useApi(() => (accountId ? api.importBatches(accountId) : Promise.resolve([])), [accountId])

  // Until the user edits the dates, suggest the span of the imported bank statements.
  const bank = (batches.data ?? []).filter((b) => b.source === 'Bank' && b.periodStart && b.periodEnd)
  const suggested = {
    start: bank.map((b) => b.periodStart!).sort()[0] ?? '',
    end: bank.map((b) => b.periodEnd!).sort().at(-1) ?? '',
  }
  const start = period?.account === accountId ? period.start : suggested.start
  const end = period?.account === accountId ? period.end : suggested.end
  const setDates = (s: string, e: string) => setPeriod({ account: accountId, start: s, end: e })

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      const run = await api.startRun(accountId, start, end)
      navigate(`/reconciliation/${run.id}`)
    } catch (err) {
      if (err instanceof ApiError) {
        const errors = err.body?.errors as Record<string, string[]> | undefined
        setError(errors ? Object.values(errors).flat().join(' ') : err.message)
      } else setError('Could not start the run.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold">Reconciliation</h1>
        <p className="text-sm text-slate-500">
          A run matches bank and cashbook transactions with deterministic rules. It only suggests matches; a person decides.
        </p>
      </div>

      <section className="rounded-xl border border-slate-200 bg-white p-5">
        {!canRun && (
          <p className="mb-4 rounded-md bg-slate-50 px-3 py-2 text-sm text-slate-600">
            Only Finance Officers can start a run. You can open existing runs below.
          </p>
        )}
        <form onSubmit={onSubmit} className="grid items-end gap-4 md:grid-cols-4">
          <div className="md:col-span-2">
            <BankAccountSelect value={accountId} onChange={setAccountId} />
          </div>
          <DateField label="Period start" value={start} onChange={(v) => setDates(v, end)} disabled={!canRun} />
          <DateField label="Period end" value={end} onChange={(v) => setDates(start, v)} disabled={!canRun} />
          <div className="md:col-span-4">
            <button type="submit" disabled={!canRun || busy || !accountId || !start || !end}
              className="rounded-md bg-teal-700 px-4 py-2 text-sm font-medium text-white hover:bg-teal-800 disabled:opacity-50">
              {busy ? 'Matching…' : 'Run matching'}
            </button>
            {error && <span className="ml-4 text-sm text-red-700">{error}</span>}
          </div>
        </form>
      </section>

      <section className="overflow-x-auto rounded-xl border border-slate-200 bg-white">
        <h2 className="border-b border-slate-200 px-5 py-3 font-semibold">Runs</h2>
        {runs.data && runs.data.length === 0 && <p className="px-5 py-4 text-sm text-slate-500">No runs for this account yet.</p>}
        {runs.data && runs.data.length > 0 && (
          <table className="w-full text-sm">
            <thead className="bg-slate-50 text-left text-slate-500">
              <tr>
                <th className="px-5 py-2">Started</th>
                <th className="px-5 py-2">Period</th>
                <th className="px-5 py-2">Status</th>
                <th className="px-5 py-2 text-right">Suggested</th>
                <th className="px-5 py-2 text-right">Ambiguous</th>
                <th className="px-5 py-2 text-right">Unmatched bank</th>
                <th className="px-5 py-2 text-right">Unmatched cashbook</th>
              </tr>
            </thead>
            <tbody>
              {runs.data.map((r) => (
                <tr key={r.id} className="border-t border-slate-100 hover:bg-slate-50">
                  <td className="whitespace-nowrap px-5 py-2">
                    <Link to={`/reconciliation/${r.id}`} className="font-medium text-teal-700 hover:underline">
                      {new Date(r.createdAt).toLocaleString('en-MY')}
                    </Link>
                  </td>
                  <td className="whitespace-nowrap px-5 py-2">{formatDate(r.periodStart)} – {formatDate(r.periodEnd)}</td>
                  <td className="px-5 py-2">
                    <span className={`rounded-full px-2 py-0.5 text-xs font-medium ${runStatusClass[r.status]}`}>{r.status}</span>
                  </td>
                  <td className="px-5 py-2 text-right tabular-nums">{r.suggested.toLocaleString()}</td>
                  <td className="px-5 py-2 text-right tabular-nums">{r.ambiguous.toLocaleString()}</td>
                  {/* A superseded run has handed its open suggestions to a newer run, so its unmatched counts mean nothing. */}
                  <td className="px-5 py-2 text-right tabular-nums">
                    {r.status === 'Superseded' ? <span className="text-slate-300">—</span> : (
                      <>{r.unmatchedBank.toLocaleString()} <span className="text-xs text-slate-400">({formatMoney(r.unmatchedBankAmount)})</span></>
                    )}
                  </td>
                  <td className="px-5 py-2 text-right tabular-nums">
                    {r.status === 'Superseded' ? <span className="text-slate-300">—</span> : (
                      <>{r.unmatchedCashbook.toLocaleString()} <span className="text-xs text-slate-400">({formatMoney(r.unmatchedCashbookAmount)})</span></>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>
    </div>
  )
}

function DateField({ label, value, onChange, disabled }: { label: string; value: string; onChange: (v: string) => void; disabled: boolean }) {
  return (
    <label className="block">
      <span className="text-sm font-medium text-slate-700">{label}</span>
      <input type="date" value={value} onChange={(e) => onChange(e.target.value)} disabled={disabled}
        className="mt-1 w-full rounded-md border border-slate-300 px-3 py-2 text-sm" />
    </label>
  )
}
