import { useEffect, useState } from 'react'
import { BankAccountSelect } from '../../components/BankAccountSelect'
import { useApi } from '../../hooks/useApi'
import { api } from '../../services/api'
import type { TransactionSource } from '../../types/api'
import { formatDate, formatMoney } from '../../utils/format'

const PAGE_SIZE = 50

export function TransactionsPage() {
  const [accountId, setAccountId] = useState('')
  const [source, setSource] = useState<TransactionSource>('Bank')
  const [from, setFrom] = useState('')
  const [to, setTo] = useState('')
  const [searchInput, setSearchInput] = useState('')
  const [search, setSearch] = useState('')
  const [page, setPage] = useState(1)

  // Any filter change starts again at page 1.
  const resetting = <V,>(set: (v: V) => void) => (v: V) => {
    set(v)
    setPage(1)
  }

  // Debounce typing so every keystroke does not hit the API.
  useEffect(() => {
    const t = setTimeout(() => {
      setSearch(searchInput)
      setPage(1)
    }, 300)
    return () => clearTimeout(t)
  }, [searchInput])

  const { data, error, loading } = useApi(
    () =>
      accountId
        ? api.transactions(source, { bankAccountId: accountId, from, to, search, page, pageSize: PAGE_SIZE })
        : Promise.resolve(null),
    [accountId, source, from, to, search, page],
  )

  const first = data && data.total > 0 ? (data.page - 1) * data.pageSize + 1 : 0
  const last = data ? Math.min(data.page * data.pageSize, data.total) : 0
  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1

  return (
    <div className="space-y-6">
      <h1 className="text-2xl font-bold">Transactions</h1>

      <section className="grid gap-4 rounded-xl border border-slate-200 bg-white p-5 md:grid-cols-4">
        <div className="md:col-span-2">
          <BankAccountSelect value={accountId} onChange={resetting(setAccountId)} />
        </div>
        <DateInput label="From" value={from} onChange={resetting(setFrom)} />
        <DateInput label="To" value={to} onChange={resetting(setTo)} />
        <div className="flex gap-1 self-end rounded-md bg-slate-100 p-1 text-sm md:col-span-2">
          {(['Bank', 'Cashbook'] as const).map((s) => (
            <button key={s} onClick={() => resetting(setSource)(s)}
              className={`flex-1 rounded px-3 py-1.5 ${source === s ? 'bg-white font-medium shadow-sm' : 'text-slate-600'}`}>
              {s === 'Bank' ? 'Bank statement' : 'Cashbook'}
            </button>
          ))}
        </div>
        <label className="block md:col-span-2">
          <span className="text-sm font-medium text-slate-700">Search description or reference</span>
          <input value={searchInput} onChange={(e) => setSearchInput(e.target.value)} placeholder="e.g. ABC ENTERPRISE or INV-2026"
            className="mt-1 w-full rounded-md border border-slate-300 px-3 py-2 text-sm" />
        </label>
      </section>

      {data && (
        <div className="grid gap-4 sm:grid-cols-3">
          <Total label="Transactions" value={data.total.toLocaleString()} />
          <Total label="Money in" value={formatMoney(data.totalMoneyIn)} tone="in" />
          <Total label="Money out" value={formatMoney(data.totalMoneyOut)} tone="out" />
        </div>
      )}

      <section className="overflow-x-auto rounded-xl border border-slate-200 bg-white">
        {error && <p className="px-5 py-4 text-sm text-red-700">{error}</p>}
        {loading && !data && <p className="px-5 py-4 text-sm text-slate-500">Loading…</p>}
        {data && data.items.length === 0 && <p className="px-5 py-4 text-sm text-slate-500">No transactions match these filters.</p>}
        {data && data.items.length > 0 && (
          <table className={`w-full text-sm ${loading ? 'opacity-60' : ''}`}>
            <thead className="bg-slate-50 text-left text-slate-500">
              <tr>
                <th className="px-4 py-2 text-right">Row</th>
                <th className="px-4 py-2">Date</th>
                {source === 'Cashbook' && <th className="px-4 py-2">Voucher</th>}
                <th className="px-4 py-2">Description</th>
                <th className="px-4 py-2">Reference</th>
                <th className="px-4 py-2 text-right">Amount</th>
              </tr>
            </thead>
            <tbody>
              {data.items.map((t) => (
                <tr key={t.id} className="border-t border-slate-100 align-top">
                  <td className="px-4 py-2 text-right tabular-nums text-slate-400">{t.sourceRowNumber}</td>
                  <td className="whitespace-nowrap px-4 py-2">{formatDate(t.date)}</td>
                  {source === 'Cashbook' && <td className="px-4 py-2 font-mono text-xs">{t.voucherNo}</td>}
                  <td className="px-4 py-2">
                    <div>{t.description}</div>
                    {t.normalizedDescription && t.normalizedDescription !== t.description.toUpperCase() && (
                      <div className="text-xs text-slate-400">→ {t.normalizedDescription}</div>
                    )}
                  </td>
                  <td className="px-4 py-2 font-mono text-xs">{t.reference ?? <span className="text-slate-300">—</span>}</td>
                  <td className={`whitespace-nowrap px-4 py-2 text-right tabular-nums ${t.amount < 0 ? 'text-red-700' : 'text-emerald-700'}`}>
                    {formatMoney(t.amount)}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
        {data && data.total > 0 && (
          <div className="flex items-center justify-between border-t border-slate-200 px-4 py-3 text-sm">
            <span className="text-slate-500">{first.toLocaleString()}–{last.toLocaleString()} of {data.total.toLocaleString()}</span>
            <div className="flex gap-2">
              <button onClick={() => setPage((p) => p - 1)} disabled={page <= 1}
                className="rounded-md border border-slate-300 px-3 py-1 disabled:opacity-40">Previous</button>
              <span className="px-2 py-1 text-slate-500">Page {page} of {pages}</span>
              <button onClick={() => setPage((p) => p + 1)} disabled={page >= pages}
                className="rounded-md border border-slate-300 px-3 py-1 disabled:opacity-40">Next</button>
            </div>
          </div>
        )}
      </section>
    </div>
  )
}

function DateInput({ label, value, onChange }: { label: string; value: string; onChange: (v: string) => void }) {
  return (
    <label className="block">
      <span className="text-sm font-medium text-slate-700">{label}</span>
      <input type="date" value={value} onChange={(e) => onChange(e.target.value)}
        className="mt-1 w-full rounded-md border border-slate-300 px-3 py-2 text-sm" />
    </label>
  )
}

function Total({ label, value, tone }: { label: string; value: string; tone?: 'in' | 'out' }) {
  const color = tone === 'in' ? 'text-emerald-700' : tone === 'out' ? 'text-red-700' : 'text-slate-900'
  return (
    <div className="rounded-xl border border-slate-200 bg-white px-5 py-4">
      <div className="text-sm text-slate-500">{label}</div>
      <div className={`text-xl font-semibold tabular-nums ${color}`}>{value}</div>
    </div>
  )
}
