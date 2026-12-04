export type UserRole = 'Admin' | 'FinanceOfficer' | 'FinanceManager' | 'Auditor'

export interface UserInfo {
  id: string
  email: string
  fullName: string
  role: UserRole
  organizationId: string
  organizationName: string
}

export interface LoginResponse {
  accessToken: string
  expiresAt: string
  user: UserInfo
}

export interface BankAccount {
  id: string
  name: string
  bankName: string
  accountNumberMasked: string
  currency: string
  createdAt: string
}

export interface AuditLogEntry {
  id: number
  userId: string | null
  entityType: string
  entityId: string | null
  action: string
  details: string | null
  createdAt: string
}

export const roleLabels: Record<UserRole, string> = {
  Admin: 'Admin',
  FinanceOfficer: 'Finance Officer',
  FinanceManager: 'Finance Manager',
  Auditor: 'Auditor',
}
