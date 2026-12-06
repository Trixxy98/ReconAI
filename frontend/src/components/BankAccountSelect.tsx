import { useEffect } from 'react'
import { useApi } from '../hooks/useApi'
import { api } from '../services/api'

interface Props {
  value: string
  onChange: (id: string) => void
}

/** Lists the caller's bank accounts and picks the first one when nothing is selected yet. */
export function BankAccountSelect({ value, onChange }: Props) {
  const { data: accounts } = useApi(api.bankAccounts)

  useEffect(() => {
    if (!value && accounts && accounts.length > 0) onChange(accounts[0].id)
  }, [accounts, value, onChange])

  return (
    <label className="block">
      <span className="text-sm font-medium text-slate-700">Bank account</span>
      <select value={value} onChange={(e) => onChange(e.target.value)}
        className="mt-1 w-full rounded-md border border-slate-300 bg-white px-3 py-2 text-sm">
        {accounts?.map((a) => (
          <option key={a.id} value={a.id}>
            {a.name} ({a.accountNumberMasked}, {a.currency})
          </option>
        ))}
      </select>
    </label>
  )
}
