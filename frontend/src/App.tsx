import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom'
import { Layout } from './components/Layout'
import { AuthProvider, useAuth } from './features/auth/AuthContext'
import { LoginPage } from './features/auth/LoginPage'
import { DashboardPage } from './features/dashboard/DashboardPage'
import { DocumentsPage } from './features/documents/DocumentsPage'
import { SearchPage } from './features/documents/SearchPage'
import { AskPage } from './features/documents/AskPage'
import { ImportsPage } from './features/imports/ImportsPage'
import { ReconciliationPage } from './features/reconciliation/ReconciliationPage'
import { RunPage } from './features/reconciliation/RunPage'
import { TransactionsPage } from './features/transactions/TransactionsPage'
import { InvestigationPage } from './features/investigations/InvestigationPage'
import { InvestigationsPage } from './features/investigations/InvestigationsPage'
import { AuditPage } from './pages/AuditPage'

function RequireAuth() {
  const { user, loading } = useAuth()
  if (loading) return <p className="p-8 text-slate-500">Loading…</p>
  return user ? <Layout /> : <Navigate to="/login" replace />
}

export default function App() {
  return (
    <AuthProvider>
      <BrowserRouter>
        <Routes>
          <Route path="/login" element={<LoginPage />} />
          <Route element={<RequireAuth />}>
            <Route path="/" element={<DashboardPage />} />
            <Route path="/imports" element={<ImportsPage />} />
            <Route path="/transactions" element={<TransactionsPage />} />
            <Route path="/reconciliation" element={<ReconciliationPage />} />
            <Route path="/reconciliation/:id" element={<RunPage />} />
            <Route path="/documents" element={<DocumentsPage />} />
            <Route path="/search" element={<SearchPage />} />
            <Route path="/ask" element={<AskPage />} />
            <Route path="/investigations" element={<InvestigationsPage />} />
            <Route path="/investigations/:id" element={<InvestigationPage />} />
            <Route path="/audit" element={<AuditPage />} />
          </Route>
          <Route path="*" element={<Navigate to="/" replace />} />
        </Routes>
      </BrowserRouter>
    </AuthProvider>
  )
}
