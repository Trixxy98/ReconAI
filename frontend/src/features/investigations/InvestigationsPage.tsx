import { Link } from 'react-router-dom'
import { useApi } from '../../hooks/useApi'
import { api } from '../../services/api'
import { formatDate, formatMoney } from '../../utils/format'
import { investigationStatusClass } from './labels'

export function InvestigationsPage() {
  const { data, error, loading } = useApi(() => api.investigations(), [])
  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold">Investigations</h1>
        <p className="text-sm text-slate-500">
          Unmatched bank transactions under investigation. Open one from a run's exceptions with "Investigate".
        </p>
      </div>
      {error && <p className="rounded-md bg-red-50 px-3 py-2 text-sm text-red-700">{error}</p>}
      <div className="overflow-x-auto rounded-xl border border-slate-200 bg-white">
        {data && data.length === 0 && <p className="px-5 py-4 text-sm text-slate-500">No investigations yet.</p>}
        {data && data.length > 0 && (
          <table className={`w-full text-sm ${loading ? 'opacity-60' : ''}`}>
            <thead className="bg-slate-50 text-left text-slate-500">
              <tr>
                <th className="px-4 py-2">Bank transaction</th>
                <th className="px-4 py-2 text-right">Amount</th>
                <th className="px-4 py-2">Status</th>
                <th className="px-4 py-2">Opened</th>
              </tr>
            </thead>
            <tbody>
              {data.map((i) => (
                <tr key={i.id} className="border-t border-slate-100">
                  <td className="px-4 py-2">
                    <Link to={`/investigations/${i.id}`} className="text-teal-800 hover:underline">{i.description}</Link>
                    <div className="text-xs text-slate-400">{formatDate(i.date)}</div>
                  </td>
                  <td className={`whitespace-nowrap px-4 py-2 text-right tabular-nums ${i.amount < 0 ? 'text-red-700' : 'text-emerald-700'}`}>
                    {formatMoney(i.amount)}
                  </td>
                  <td className="px-4 py-2">
                    <span className={`rounded-full px-2 py-0.5 text-xs font-medium ${investigationStatusClass[i.status]}`}>{i.status}</span>
                  </td>
                  <td className="px-4 py-2 text-slate-500">{new Date(i.createdAt).toLocaleDateString('en-MY')}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
    </div>
  )
}
