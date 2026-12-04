import { useApi } from '../hooks/useApi'
import { api } from '../services/api'

export function AuditPage() {
  const { data, error, loading } = useApi(() => api.auditLogs(50))
  return (
    <div className="space-y-4">
      <h1 className="text-2xl font-bold">Audit log</h1>
      {loading && <p className="text-sm text-slate-500">Loading…</p>}
      {error && <p className="text-sm text-red-700">{error}</p>}
      {data && (
        <div className="overflow-hidden rounded-xl border border-slate-200 bg-white">
          <table className="w-full text-sm">
            <thead className="bg-slate-50 text-left text-slate-500">
              <tr><th className="px-4 py-2">Time</th><th className="px-4 py-2">Entity</th><th className="px-4 py-2">Action</th><th className="px-4 py-2">Details</th></tr>
            </thead>
            <tbody>
              {data.map((e) => (
                <tr key={e.id} className="border-t border-slate-100 align-top">
                  <td className="whitespace-nowrap px-4 py-2">{new Date(e.createdAt).toLocaleString()}</td>
                  <td className="px-4 py-2">{e.entityType}</td>
                  <td className="px-4 py-2 font-medium">{e.action}</td>
                  <td className="px-4 py-2 font-mono text-xs text-slate-600">{e.details}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  )
}
