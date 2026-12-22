import { NavLink, Outlet } from 'react-router-dom'
import { useAuth } from '../features/auth/AuthContext'
import { roleLabels } from '../types/api'

const nav = [
  { to: '/', label: 'Dashboard' },
  { to: '/imports', label: 'Import' },
  { to: '/transactions', label: 'Transactions' },
  { to: '/reconciliation', label: 'Reconciliation' },
  { to: '/investigations', label: 'Investigations' },
  { to: '/documents', label: 'Documents' },
  { to: '/search', label: 'Search' },
  { to: '/ask', label: 'Ask' },
  { to: '/audit', label: 'Audit log' },
]

export function Layout() {
  const { user, logout } = useAuth()
  return (
    <div className="min-h-screen">
      <header className="border-b border-slate-200 bg-white">
        <div className="mx-auto flex max-w-6xl items-center justify-between px-6 py-3">
          <div className="flex items-center gap-8">
            <span className="text-lg font-bold text-slate-900">ReconAI</span>
            <nav className="flex gap-4 text-sm">
              {nav.map((n) => (
                <NavLink key={n.to} to={n.to} end={n.to === '/'}
                  className={({ isActive }) => `whitespace-nowrap ${isActive ? 'font-semibold text-teal-700' : 'text-slate-600 hover:text-slate-900'}`}>
                  {n.label}
                </NavLink>
              ))}
            </nav>
          </div>
          <div className="flex items-center gap-4 text-sm">
            <div className="text-right">
              <div className="font-medium">{user?.fullName}</div>
              <div className="text-xs text-slate-500">{user && roleLabels[user.role]} · {user?.organizationName}</div>
            </div>
            <button onClick={logout} className="whitespace-nowrap rounded-md border border-slate-300 px-3 py-1.5 hover:bg-slate-50">Sign out</button>
          </div>
        </div>
      </header>
      <main className="mx-auto max-w-6xl px-6 py-8">
        <Outlet />
      </main>
    </div>
  )
}
