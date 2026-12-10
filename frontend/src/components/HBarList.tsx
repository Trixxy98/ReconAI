import { Link } from 'react-router-dom'

export interface HBar {
  key: string
  label: string
  /** Bar length. */
  value: number
  /** Text shown at the end of the row (defaults to the value). */
  display?: string
  hint?: string
  to?: string
}

/**
 * Single-series horizontal bars: one hue, no legend (the section title names the series), values in text
 * ink and always visible so the bar is never the only carrier of the number. Hover shows a tooltip.
 */
export function HBarList({ bars, unit }: { bars: HBar[]; unit: string }) {
  const max = Math.max(1, ...bars.map((b) => b.value))
  return (
    <ul className="space-y-2">
      {bars.map((b) => {
        const row = (
          <div className="group relative grid grid-cols-[minmax(9rem,14rem)_1fr_4.5rem] items-center gap-3 rounded px-1 py-1 hover:bg-slate-50">
            <span className="truncate text-sm text-slate-700">{b.label}</span>
            <span className="h-2.5 rounded-r bg-slate-100">
              {/* 4px rounded data end; square at the baseline. */}
              <span className="block h-full rounded-r bg-teal-600" style={{ width: `${(b.value / max) * 100}%` }} />
            </span>
            <span className="text-right text-sm tabular-nums text-slate-900">{b.display ?? b.value.toLocaleString()}</span>
            <span role="tooltip"
              className="pointer-events-none absolute left-1/2 top-full z-10 mt-1 hidden -translate-x-1/2 whitespace-nowrap rounded-md bg-slate-900 px-2 py-1 text-xs text-white shadow group-hover:block">
              {b.label}: {b.value.toLocaleString()} {unit}{b.hint ? ` · ${b.hint}` : ''}
            </span>
          </div>
        )
        return <li key={b.key}>{b.to ? <Link to={b.to}>{row}</Link> : row}</li>
      })}
    </ul>
  )
}
