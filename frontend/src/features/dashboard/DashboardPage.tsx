import { useApi } from '../../hooks/useApi'
import { api } from '../../services/api'

export function DashboardPage() {
  const { data: accounts, error, loading } = useApi(api.bankAccounts)

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold">Dashboard</h1>
        <p className="text-sm text-slate-500">Reconciliation runs arrive in week 3. Import files and browse transactions from the menu.</p>
      </div>
      <section className="rounded-xl border border-slate-200 bg-white">
        <h2 className="border-b border-slate-200 px-5 py-3 font-semibold">Bank accounts</h2>
        {loading && <p className="px-5 py-4 text-sm text-slate-500">Loading…</p>}
        {error && <p className="px-5 py-4 text-sm text-red-700">{error}</p>}
        {accounts && accounts.length === 0 && <p className="px-5 py-4 text-sm text-slate-500">No bank accounts yet.</p>}
        {accounts && accounts.length > 0 && (
          <table className="w-full text-sm">
            <thead className="bg-slate-50 text-left text-slate-500">
              <tr><th className="px-5 py-2">Name</th><th className="px-5 py-2">Bank</th><th className="px-5 py-2">Account</th><th className="px-5 py-2">Currency</th></tr>
            </thead>
            <tbody>
              {accounts.map((a) => (
                <tr key={a.id} className="border-t border-slate-100">
                  <td className="px-5 py-2 font-medium">{a.name}</td>
                  <td className="px-5 py-2">{a.bankName}</td>
                  <td className="px-5 py-2 font-mono">{a.accountNumberMasked}</td>
                  <td className="px-5 py-2">{a.currency}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>
    </div>
  )
}
