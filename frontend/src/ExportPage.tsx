import { useEffect, useMemo, useState } from 'react'
import { api, type DocSummary, type ExportRequest, type Profile, type Report, type SheetInfo, type Workbook } from './api'
import { show, when } from './format'

/** Two scans of one invoice must not be counted twice, so only the first copy is selected. */
function firstCopies(docs: DocSummary[]) {
  const seen = new Set<string>()
  return new Set(docs.filter((d) => !d.duplicateKey || (!seen.has(d.duplicateKey) && seen.add(d.duplicateKey))).map((d) => d.id))
}

export function ExportPage({ profiles }: { profiles: Profile[] }) {
  const [docs, setDocs] = useState<DocSummary[]>([])
  const [workbooks, setWorkbooks] = useState<Workbook[]>([])
  const [typeId, setTypeId] = useState('')
  const [chosen, setChosen] = useState<Set<string>>(new Set())
  const [mode, setMode] = useState<'documents' | 'rows'>('documents')
  const [workbookId, setWorkbookId] = useState('')
  const [sheets, setSheets] = useState<string[]>([])
  const [sheet, setSheet] = useState('')
  const [info, setInfo] = useState<SheetInfo | null>(null)
  const [mapping, setMapping] = useState<Record<number, string>>({})
  const [records, setRecords] = useState<Record<string, string | null>[]>([])
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [result, setResult] = useState<{ workbookId: string; report: Report } | null>(null)

  const profile = profiles.find((p) => p.id === typeId)
  const fail = (e: Error) => setError(e.message)

  useEffect(() => {
    Promise.all([api.documents(), api.workbooks()]).then(([d, w]) => {
      const ready = d.filter((x) => x.status === 'approved')
      setDocs(ready)
      setWorkbooks(w)
      const first = ready[0]?.typeId
      if (first) { setTypeId(first); setChosen(firstCopies(ready.filter((x) => x.typeId === first))) }
    }).catch(fail)
  }, [])

  useEffect(() => {
    setSheets([]); setSheet(''); setInfo(null)
    if (workbookId) api.sheets(workbookId).then((s) => { setSheets(s); setSheet(s[0]) }).catch(fail)
  }, [workbookId])

  const options = useMemo(() => {
    if (!profile) return []
    const list = mode === 'rows' ? [...(profile.columns ?? []).filter((c) => c.type !== 'integer'), ...profile.fields] : profile.fields
    return list.filter((f, i) => list.findIndex((x) => x.name === f.name) === i)
  }, [profile, mode])

  const inspect = (headerRow?: number) => {
    setError('')
    setInfo(null)
    api.inspect(workbookId, sheet, typeId, headerRow).then(setInfo).catch(fail)
  }
  useEffect(() => { if (workbookId && sheet && typeId) inspect() }, [workbookId, sheet, typeId]) // eslint-disable-line

  useEffect(() => {
    if (!info) return
    const next: Record<number, string> = {}
    for (const c of info.columns) {
      if (c.hasFormula) continue
      if (c.suggested === 'stt') next[c.number] = '#'
      else if (c.suggested && options.some((o) => o.name === c.suggested)) next[c.number] = c.suggested
    }
    setMapping(next)
  }, [info, options])

  const request: ExportRequest | null = info && chosen.size > 0 ? { workbookId, sheet, headerRow: info.headerRow, typeId, mode, mapping, documentIds: [...chosen] } : null
  const signature = [typeId, mode, info?.sheet, ...chosen].join('|')
  useEffect(() => {
    setRecords([])
    if (request) api.preview(request).then(setRecords).catch(fail)
  }, [signature]) // eslint-disable-line

  async function uploadWorkbook(file?: File) {
    if (!file) return
    setError('')
    try {
      const w = await api.uploadWorkbook(file)
      setWorkbooks((x) => [w, ...x])
      setWorkbookId(w.id)
    } catch (e) { fail(e as Error) }
  }

  async function submit() {
    if (!request) return
    setBusy(true)
    setError('')
    try { setResult(await api.export(request)) } catch (e) { fail(e as Error) } finally { setBusy(false) }
  }

  if (result) return <Done {...result} />
  if (docs.length === 0 && !error) return <div className="empty"><p>Chưa có tài liệu nào được duyệt để xuất. Hãy kiểm tra và duyệt tài liệu trước.</p><a className="primary" href="#/">Mở danh sách tài liệu</a></div>

  const sameType = docs.filter((d) => d.typeId === typeId)
  const copies = firstCopies(sameType)
  const typeOf = (name: string) => options.find((o) => o.name === name)?.type ?? 'text'

  return (
    <div className="export">
      <h1>Xuất dữ liệu vào file Excel có sẵn</h1>
      {error && <p className="banner" role="alert">{error}</p>}

      <section>
        <h2>1. Chọn tài liệu đã duyệt</h2>
        <div className="bar">
          <select value={typeId} aria-label="Loại tài liệu" onChange={(e) => { setTypeId(e.target.value); setMode('documents'); setChosen(firstCopies(docs.filter((d) => d.typeId === e.target.value))) }}>
            {profiles.filter((p) => docs.some((d) => d.typeId === p.id)).map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
          </select>
          {profile?.columns && (
            <div className="filters" role="group" aria-label="Cách ghi">
              <button aria-pressed={mode === 'documents'} onClick={() => setMode('documents')}>Mỗi tài liệu một dòng</button>
              <button aria-pressed={mode === 'rows'} onClick={() => setMode('rows')}>Mỗi mặt hàng một dòng</button>
            </div>
          )}
        </div>
        <ul className="picks">
          {sameType.map((d) => (
            <li key={d.id}><label><input type="checkbox" checked={chosen.has(d.id)} onChange={() => setChosen((c) => { const n = new Set(c); if (!n.delete(d.id)) n.add(d.id); return n })} /> {d.fileName}{!copies.has(d.id) && <span className="quiet"> (trùng với tài liệu khác)</span>}</label></li>
          ))}
        </ul>
      </section>

      <section>
        <h2>2. Chọn file Excel</h2>
        <div className="bar">
          <label className="file">Tải file .xlsx lên<input type="file" accept=".xlsx" onChange={(e) => { void uploadWorkbook(e.target.files?.[0]); e.target.value = '' }} /></label>
          {workbooks.length > 0 && (
            <select value={workbookId} onChange={(e) => setWorkbookId(e.target.value)} aria-label="File Excel đã có">
              <option value="">Hoặc chọn file đã có…</option>
              {workbooks.map((w) => <option key={w.id} value={w.id}>{w.fileName} ({w.parentId ? 'bản đã ghi' : 'bản gốc'}, {when(w.createdAt)})</option>)}
            </select>
          )}
          {sheets.length > 1 && <select value={sheet} onChange={(e) => setSheet(e.target.value)} aria-label="Trang tính">{sheets.map((s) => <option key={s}>{s}</option>)}</select>}
        </div>
      </section>

      {info && (
        <section>
          <h2>3. Ghép cột</h2>
          <p>
            Dòng tiêu đề{' '}
            <input className="tiny" type="number" min={1} key={info.headerRow} defaultValue={info.headerRow} aria-label="Dòng tiêu đề" onBlur={(e) => { const n = Number(e.target.value); if (n > 0 && n !== info.headerRow) inspect(n) }} />.
            {' '}Dữ liệu mới được ghi từ dòng {info.lastDataRow + 1}{info.totalRow ? `, phía trên dòng tổng (dòng ${info.totalRow})` : ''}.
          </p>
          <div className="scroll">
            <table className="ledger">
              <thead>
                <tr>{info.columns.map((c) => <th key={c.number}>{c.letter}. {c.header}</th>)}</tr>
                <tr className="map">
                  {info.columns.map((c) => (
                    <th key={c.number}>
                      {c.hasFormula ? <span className="formula">Công thức, giữ nguyên</span> : (
                        <select value={mapping[c.number] ?? ''} aria-label={`Dữ liệu cho cột ${c.header}`} onChange={(e) => setMapping((m) => { const n = { ...m }; if (e.target.value) n[c.number] = e.target.value; else delete n[c.number]; return n })}>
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
          <div className="actions">
            <button className="primary" disabled={busy || records.length === 0 || Object.keys(mapping).length === 0} onClick={submit}>{busy ? 'Đang ghi…' : `Ghi ${records.length} dòng vào Excel`}</button>
            <span className="quiet">File gốc được giữ nguyên, kết quả là một bản mới.</span>
          </div>
        </section>
      )}
    </div>
  )
}

function Done({ workbookId, report: r }: { workbookId: string; report: Report }) {
  return (
    <div className="done">
      <h1>Đã ghi {r.rowsWritten} dòng vào Excel</h1>
      <dl>
        <dt>Vị trí</dt><dd>Dòng {r.firstRow} đến {r.lastRow}{r.rowsInserted > 0 && `, trong đó chèn thêm ${r.rowsInserted} dòng phía trên dòng tổng`}</dd>
        <dt>Công thức</dt><dd>{r.formulasBefore} công thức ban đầu, hiện có {r.formulasAfter}</dd>
        {r.protectedColumns.length > 0 && <><dt>Cột tính tự động</dt><dd>{r.protectedColumns.join(', ')}</dd></>}
        <dt>Phần còn lại của file</dt><dd>{r.unchangedParts} thành phần giữ nguyên từng byte, {r.changedParts.length} thành phần được cập nhật</dd>
      </dl>
      <div className="actions"><a className="primary" href={api.workbookUrl(workbookId)}>Tải file Excel</a><a href="#/">Về danh sách tài liệu</a></div>
    </div>
  )
}
