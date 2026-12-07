interface Props {
  page: number
  pageSize: number
  total: number
  onPage: (page: number) => void
}

export function Pager({ page, pageSize, total, onPage }: Props) {
  if (total === 0) return null
  const pages = Math.max(1, Math.ceil(total / pageSize))
  const first = (page - 1) * pageSize + 1
  const last = Math.min(page * pageSize, total)
  return (
    <div className="flex items-center justify-between border-t border-slate-200 px-4 py-3 text-sm">
      <span className="text-slate-500">{first.toLocaleString()}–{last.toLocaleString()} of {total.toLocaleString()}</span>
      <div className="flex gap-2">
        <button onClick={() => onPage(page - 1)} disabled={page <= 1}
          className="rounded-md border border-slate-300 px-3 py-1 disabled:opacity-40">Previous</button>
        <span className="px-2 py-1 text-slate-500">Page {page} of {pages}</span>
        <button onClick={() => onPage(page + 1)} disabled={page >= pages}
          className="rounded-md border border-slate-300 px-3 py-1 disabled:opacity-40">Next</button>
      </div>
    </div>
  )
}
