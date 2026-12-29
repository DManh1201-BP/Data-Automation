import type { DocSummary, FieldDef, Profile, SheetInfo } from './api'
import { show } from './format'

export type Mode = 'documents' | 'rows'

/** Fields that can be written to a column, for one row per document or one row per item. */
export function fieldOptions(profile: Profile | undefined, mode: Mode): FieldDef[] {
  if (!profile) return []
  const list = mode === 'rows' ? [...(profile.columns ?? []).filter((c) => c.type !== 'integer'), ...profile.fields] : profile.fields
  return list.filter((f, i) => list.findIndex((x) => x.name === f.name) === i)
}

export function proposeMapping(info: SheetInfo, options: FieldDef[]): Record<number, string> {
  const mapping: Record<number, string> = {}
  for (const c of info.columns) {
    if (c.hasFormula || c.prefilled) continue
    if (c.suggested === 'stt') mapping[c.number] = '#'
    else if (c.suggested && options.some((o) => o.name === c.suggested)) mapping[c.number] = c.suggested
  }
  return mapping
}

/** Two scans of one paper must not be counted twice: keeps the first copy, and none if the paper was written before. */
export function firstCopies(docs: DocSummary[], written: DocSummary[] = []) {
  const seen = new Set(written.map((d) => d.duplicateKey))
  return new Set(docs.filter((d) => !d.duplicateKey || (!seen.has(d.duplicateKey) && seen.add(d.duplicateKey))).map((d) => d.id))
}

type Props = {
  info: SheetInfo; options: FieldDef[]; mapping: Record<number, string>; onChange: (m: Record<number, string>) => void
  onHeaderRow: (row: number) => void; records?: Record<string, string | null>[]
}

export function Mapping({ info, options, mapping, onChange, onHeaderRow, records = [] }: Props) {
  const typeOf = (name: string) => options.find((o) => o.name === name)?.type ?? 'text'
  const set = (column: number, field: string) => {
    const next = { ...mapping }
    if (field) next[column] = field
    else delete next[column]
    onChange(next)
  }
  return (
    <>
      <p>
        Dòng tiêu đề{' '}
        <input className="tiny" type="number" min={1} key={info.headerRow} defaultValue={info.headerRow} aria-label="Dòng tiêu đề" onBlur={(e) => { const n = Number(e.target.value); if (n > 0 && n !== info.headerRow) onHeaderRow(n) }} />.
        {' '}Dữ liệu mới được ghi từ dòng {info.lastDataRow + 1}{info.totalRow ? `, phía trên dòng tổng (dòng ${info.totalRow})` : ''}.{info.columns.some((c) => c.sample) && ' Hàng chữ nghiêng là dòng gần nhất trong sổ, để bạn đối chiếu.'}
      </p>
      <div className="scroll">
        <table className="ledger">
          <thead>
            <tr>{info.columns.map((c) => <th key={c.number}>{c.letter}. {c.header || <span className="quiet">(không có tiêu đề)</span>}</th>)}</tr>
            {info.columns.some((c) => c.sample) && <tr className="sample">{info.columns.map((c) => <td key={c.number} title={c.sample}>{c.sample}</td>)}</tr>}
            <tr className="map">
              {info.columns.map((c) => (
                <th key={c.number}>
                  {c.hasFormula ? <span className="formula">Công thức, giữ nguyên</span> : c.prefilled ? <span className="formula">Đã điền sẵn</span> : (
                    <select value={mapping[c.number] ?? ''} aria-label={`Dữ liệu cho cột ${c.letter} ${c.header}`} onChange={(e) => set(c.number, e.target.value)}>
                      <option value="">Để trống</option>
                      <option value="#">Số thứ tự tiếp theo</option>
                      {options.map((o) => <option key={o.name} value={o.name}>{o.label}</option>)}
                    </select>
                  )}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {records.slice(0, 8).map((r, i) => (
              <tr key={i}>{info.columns.map((c) => {
                const f = mapping[c.number]
                return <td key={c.number} className={f && f !== '#' && ['money', 'number', 'percent'].includes(typeOf(f)) ? 'num' : ''}>{c.hasFormula ? <span className="quiet">=</span> : f === '#' ? <span className="quiet">tự động</span> : f ? show(r[f], typeOf(f)) : ''}</td>
              })}</tr>
            ))}
          </tbody>
        </table>
      </div>
      {records.length > 8 && <p className="quiet">Còn {records.length - 8} dòng nữa.</p>}
    </>
  )
}
