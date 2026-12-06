import { useState, type FormEvent } from 'react'
import { BankAccountSelect } from '../../components/BankAccountSelect'
import { useApi } from '../../hooks/useApi'
import { api } from '../../services/api'
import type { ImportResult, OverlapMode, TransactionSource } from '../../types/api'
import { formatDate, formatMoney } from '../../utils/format'
import { useAuth } from '../auth/AuthContext'

const DATE_FORMATS = ['', 'dd/MM/yyyy', 'MM/dd/yyyy', 'yyyy-MM-dd', 'dd-MM-yyyy', 'dd MMM yyyy']

export function ImportsPage() {
  const { user } = useAuth()
  const canImport = user?.role === 'FinanceOfficer'

  const [accountId, setAccountId] = useState('')
  const [source, setSource] = useState<TransactionSource>('Bank')
  const [file, setFile] = useState<File | null>(null)
  const [dateFormat, setDateFormat] = useState('')
  const [busy, setBusy] = useState(false)
  const [result, setResult] = useState<ImportResult | null>(null)

  const history = useApi(() => (accountId ? api.importBatches(accountId) : Promise.resolve([])), [accountId])

  async function upload(overlapMode?: OverlapMode) {
    if (!file || !accountId) return
    setBusy(true)
    setResult(null)
    try {
      const r = await api.uploadImport(source, accountId, file, {
        mapping: dateFormat ? { dateFormat } : undefined,
        overlapMode,
      })
      setResult(r)
      if (r.kind === 'imported') history.reload()
    } catch (e) {
      setResult({ kind: 'failed', title: e instanceof Error ? e.message : 'Upload failed' })
    } finally {
      setBusy(false)
    }
  }

  function onSubmit(e: FormEvent) {
    e.preventDefault()
    void upload()
  }

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold">Import</h1>
        <p className="text-sm text-slate-500">Upload a bank statement or cashbook export (.csv or .xlsx, max 10 MB).</p>
      </div>

      <section className="rounded-xl border border-slate-200 bg-white p-5">
        {!canImport && (
          <p className="mb-4 rounded-md bg-slate-50 px-3 py-2 text-sm text-slate-600">
            Only Finance Officers can import. You can still view the import history below.
          </p>
        )}
        <form onSubmit={onSubmit} className="grid gap-4 md:grid-cols-2">
          <BankAccountSelect value={accountId} onChange={setAccountId} />

          <fieldset>
            <legend className="text-sm font-medium text-slate-700">File type</legend>
            <div className="mt-2 flex gap-4 text-sm">
              {(['Bank', 'Cashbook'] as const).map((s) => (
                <label key={s} className="flex items-center gap-2">
                  <input type="radio" name="source" checked={source === s} onChange={() => setSource(s)} disabled={!canImport} />
                  {s === 'Bank' ? 'Bank statement' : 'Cashbook'}
                </label>
              ))}
            </div>
          </fieldset>

          <label className="block">
            <span className="text-sm font-medium text-slate-700">File</span>
            <input type="file" accept=".csv,.xlsx" disabled={!canImport}
              onChange={(e) => { setFile(e.target.files?.[0] ?? null); setResult(null) }}
              className="mt-1 block w-full text-sm file:mr-3 file:rounded-md file:border-0 file:bg-slate-100 file:px-3 file:py-2" />
          </label>

          <label className="block">
            <span className="text-sm font-medium text-slate-700">Date format</span>
            <select value={dateFormat} onChange={(e) => setDateFormat(e.target.value)} disabled={!canImport}
              className="mt-1 w-full rounded-md border border-slate-300 bg-white px-3 py-2 text-sm">
              {DATE_FORMATS.map((f) => <option key={f} value={f}>{f || 'Auto-detect'}</option>)}
            </select>
          </label>

          <div className="md:col-span-2">
            <button type="submit" disabled={!canImport || !file || !accountId || busy}
              className="rounded-md bg-teal-700 px-4 py-2 text-sm font-medium text-white hover:bg-teal-800 disabled:opacity-50">
              {busy ? 'Importing…' : 'Import'}
            </button>
          </div>
        </form>
      </section>

      {result && <ResultPanel result={result} busy={busy} onSkipOverlap={() => void upload('Skip')} />}

      <section className="rounded-xl border border-slate-200 bg-white">
        <h2 className="border-b border-slate-200 px-5 py-3 font-semibold">Import history</h2>
        {history.loading && <p className="px-5 py-4 text-sm text-slate-500">Loading…</p>}
        {history.data && history.data.length === 0 && <p className="px-5 py-4 text-sm text-slate-500">No imports for this account yet.</p>}
        {history.data && history.data.length > 0 && (
          <table className="w-full text-sm">
            <thead className="bg-slate-50 text-left text-slate-500">
              <tr>
                <th className="px-5 py-2">Imported</th><th className="px-5 py-2">Type</th><th className="px-5 py-2">File</th>
                <th className="px-5 py-2 text-right">Rows</th><th className="px-5 py-2 text-right">Skipped</th><th className="px-5 py-2">Period</th>
              </tr>
            </thead>
            <tbody>
              {history.data.map((b) => (
                <tr key={b.id} className="border-t border-slate-100">
                  <td className="whitespace-nowrap px-5 py-2">{new Date(b.createdAt).toLocaleString('en-MY')}</td>
                  <td className="px-5 py-2">{b.source === 'Bank' ? 'Bank statement' : 'Cashbook'}</td>
                  <td className="px-5 py-2 font-mono text-xs">{b.fileName}</td>
                  <td className="px-5 py-2 text-right tabular-nums">{b.rowCount.toLocaleString()}</td>
                  <td className="px-5 py-2 text-right tabular-nums">{b.skippedRowCount || '—'}</td>
                  <td className="whitespace-nowrap px-5 py-2">{formatDate(b.periodStart)} – {formatDate(b.periodEnd)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>
    </div>
  )
}

function ResultPanel({ result, busy, onSkipOverlap }: { result: ImportResult; busy: boolean; onSkipOverlap: () => void }) {
  switch (result.kind) {
    case 'imported': {
      const s = result.summary
      return (
        <section className="space-y-3 rounded-xl border border-emerald-200 bg-emerald-50 p-5 text-sm">
          <h2 className="font-semibold text-emerald-900">Imported {s.rowCount.toLocaleString()} transactions from {s.fileName}</h2>
          <dl className="grid gap-x-8 gap-y-1 sm:grid-cols-2 lg:grid-cols-4">
            <Stat label="Period" value={`${formatDate(s.periodStart)} – ${formatDate(s.periodEnd)}`} />
            <Stat label="Money in" value={formatMoney(s.totalMoneyIn)} />
            <Stat label="Money out" value={formatMoney(s.totalMoneyOut)} />
            <Stat label="Skipped (already imported)" value={s.skippedOverlapCount.toLocaleString()} />
          </dl>
          <p className="text-emerald-800">Date format used: <span className="font-mono">{s.mapping.dateFormat}</span></p>
          {s.warnings.length > 0 && (
            <details className="rounded-md bg-amber-50 p-3 text-amber-900">
              <summary className="cursor-pointer font-medium">{s.warnings.length} warning(s) to review</summary>
              <ul className="mt-2 list-disc space-y-1 pl-5">
                {s.warnings.slice(0, 20).map((w, i) => <li key={i}>{w.message}</li>)}
                {s.warnings.length > 20 && <li>…and {s.warnings.length - 20} more</li>}
              </ul>
            </details>
          )}
        </section>
      )
    }
    case 'rejected':
      return (
        <section className="rounded-xl border border-red-200 bg-red-50 p-5 text-sm">
          <h2 className="font-semibold text-red-900">{result.title}</h2>
          <table className="mt-3 w-full">
            <thead className="text-left text-red-800">
              <tr><th className="py-1 pr-4">Row</th><th className="py-1 pr-4">Column</th><th className="py-1">Problem</th></tr>
            </thead>
            <tbody>
              {result.errors.map((e, i) => (
                <tr key={i} className="border-t border-red-100 align-top">
                  <td className="py-1 pr-4 tabular-nums">{e.row ?? '—'}</td>
                  <td className="py-1 pr-4">{e.column ?? '—'}</td>
                  <td className="py-1">{e.message}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {result.totalErrorCount > result.errors.length && (
            <p className="mt-2 text-red-800">Showing the first {result.errors.length} of {result.totalErrorCount}.</p>
          )}
        </section>
      )
    case 'overlap':
      return (
        <section className="space-y-3 rounded-xl border border-amber-200 bg-amber-50 p-5 text-sm text-amber-900">
          <h2 className="font-semibold">{result.title}</h2>
          <table className="w-full">
            <thead className="text-left">
              <tr><th className="py-1 pr-4">Row</th><th className="py-1 pr-4">Date</th><th className="py-1 pr-4 text-right">Amount</th><th className="py-1">Description</th></tr>
            </thead>
            <tbody>
              {result.overlappingRows.slice(0, 10).map((r) => (
                <tr key={r.row} className="border-t border-amber-100">
                  <td className="py-1 pr-4 tabular-nums">{r.row}</td>
                  <td className="py-1 pr-4">{formatDate(r.date)}</td>
                  <td className="py-1 pr-4 text-right tabular-nums">{formatMoney(r.amount)}</td>
                  <td className="py-1">{r.description}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {result.overlapCount > 10 && <p>…and {result.overlapCount - 10} more.</p>}
          {result.newRowCount > 0 && (
            <button onClick={onSkipOverlap} disabled={busy}
              className="rounded-md bg-amber-700 px-4 py-2 font-medium text-white hover:bg-amber-800 disabled:opacity-50">
              Import only the {result.newRowCount.toLocaleString()} new rows
            </button>
          )}
        </section>
      )
    case 'already_imported':
      return <Notice tone="amber" text={result.title} />
    case 'failed':
      return <Notice tone="red" text={result.title} />
  }
}

function Stat({ label, value }: { label: string; value: string }) {
  return (
    <div>
      <dt className="text-emerald-700">{label}</dt>
      <dd className="font-semibold tabular-nums text-emerald-950">{value}</dd>
    </div>
  )
}

function Notice({ tone, text }: { tone: 'amber' | 'red'; text: string }) {
  const cls = tone === 'amber' ? 'border-amber-200 bg-amber-50 text-amber-900' : 'border-red-200 bg-red-50 text-red-900'
  return <p className={`rounded-xl border p-5 text-sm font-medium ${cls}`}>{text}</p>
}
