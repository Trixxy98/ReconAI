const myr = new Intl.NumberFormat('en-MY', { style: 'currency', currency: 'MYR' })

/** Amounts arrive from the API already rounded by the database; this only formats them. */
export const formatMoney = (n: number) => myr.format(n)

export const formatDate = (iso: string | null | undefined) =>
  iso ? new Date(`${iso}T00:00:00`).toLocaleDateString('en-MY', { day: '2-digit', month: 'short', year: 'numeric' }) : '—'
