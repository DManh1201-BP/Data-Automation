import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { api, type Box, type DocDetail, type FieldDef, type Issue, type Profile, type Register, type Value } from './api'
import { missing } from './Registers'
import { isNumeric, read, show, sourceName, statusName, when } from './format'

type Texts = Record<string, string>
const keyOf = (field: string, row: number | null) => (row === null ? field : `${row}.${field}`)

export function Review({ id, profiles }: { id: string; profiles: Profile[] }) {
  const [doc, setDoc] = useState<DocDetail | null>(null)
  const [fields, setFields] = useState<Texts>({})
  const [rows, setRows] = useState<Texts[]>([])
  const [dirty, setDirty] = useState(false)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState('')
  const [active, setActive] = useState<string | null>(null)
  const [page, setPage] = useState(1)
  const [zoom, setZoom] = useState(1)
  const [registers, setRegisters] = useState<Register[]>([])
  const mark = useRef<HTMLDivElement>(null)

  const profile = profiles.find((p) => p.id === doc?.typeId)

  const accept = useCallback((d: DocDetail) => {
    const p = profiles.find((x) => x.id === d.typeId)
    setDoc(d)
    if (p) {
      setFields(Object.fromEntries(p.fields.map((f) => [f.name, show(d.fields[f.name]?.value, f.type)])))
      setRows(d.rows.map((r) => Object.fromEntries((p.columns ?? []).map((c) => [c.name, show(r[c.name]?.value, c.type)]))))
    }
    setDirty(false)
  }, [profiles])

  const load = useCallback(() => api.document(id).then(accept).catch((e: Error) => setMessage(e.message)), [id, accept])
  useEffect(() => { void load() }, [load])
  useEffect(() => { api.registers().then(setRegisters).catch(() => setRegisters([])) }, [])

  const waiting = doc?.status === 'queued' || doc?.status === 'processing'
  useEffect(() => {
    if (!waiting) return
    const t = setInterval(load, 1200)
    return () => clearInterval(t)
  }, [waiting, load])

  useEffect(() => {
    if (!dirty) return
    const warn = (e: BeforeUnloadEvent) => e.preventDefault()
    window.addEventListener('beforeunload', warn)
    return () => window.removeEventListener('beforeunload', warn)
  }, [dirty])

  const issuesAt = useMemo(() => {
    const map = new Map<string, Issue[]>()
    doc?.issues.forEach((i) => {
      if (!i.field) return
      const k = keyOf(i.field, i.row)
      map.set(k, [...(map.get(k) ?? []), i])
    })
    return map
  }, [doc])

  const valueAt = (key: string): Value | undefined => {
    const m = /^(\d+)\.(.+)$/.exec(key)
    return m ? doc?.rows[Number(m[1])]?.[m[2]] : doc?.fields[key]
  }
  const box: Box | null = (active && valueAt(active)?.box) || null
  useEffect(() => { if (box) setPage(box.page) }, [box])
  useEffect(() => { mark.current?.scrollIntoView({ block: 'nearest', inline: 'nearest' }) }, [box, page])

  if (!doc) return <p className="empty">{message || 'Đang mở tài liệu…'}</p>
  const mine = registers.filter((r) => r.typeId === doc.typeId)
  const editable = (doc.status === 'review' || doc.status === 'approved') && !busy

  const run = async (work: () => Promise<void>) => {
    setBusy(true)
    setMessage('')
    try { await work() } catch (e) { setMessage((e as Error).message) } finally { setBusy(false) }
  }
  const submit = async () => {
    const p = profile!
    return api.save(id, p.id,
      Object.fromEntries(p.fields.map((f) => [f.name, read(fields[f.name] ?? '', f.type)])),
      rows.map((r) => Object.fromEntries((p.columns ?? []).map((c) => [c.name, read(r[c.name] ?? '', c.type)]))))
  }
  const save = () => run(async () => { accept(await submit()); setMessage('Đã lưu.') })
  const approve = () => run(async () => {
    if (dirty) accept(await submit())
    accept(await api.approve(id))
  })
  const write = (r: Register) => run(async () => {
    const done = await api.writeRegister(r.id, [id])
    await load()
    setMessage(`Đã ghi vào ${r.name}, dòng ${done.report.firstRow}${done.report.lastRow > done.report.firstRow ? ` đến ${done.report.lastRow}` : ''}.${missing(done.report)}`)
  })
  const reprocess = (type?: string) => {
    if (dirty && !window.confirm('Các chỉnh sửa chưa lưu sẽ mất. Vẫn đọc lại tài liệu?')) return
    void run(async () => { await api.reprocess(id, type); await load() })
  }
  const editField = (name: string, text: string) => { setFields((f) => ({ ...f, [name]: text })); setDirty(true) }
  const editCell = (row: number, name: string, text: string) => { setRows((r) => r.map((x, i) => (i === row ? { ...x, [name]: text } : x))); setDirty(true) }
  const focusOn = (key: string) => {
    setActive(key)
    document.getElementById('v-' + key)?.focus()
  }
  const useSuggestion = (i: Issue) => {
    const def = (i.row === null ? profile!.fields : profile!.columns ?? []).find((f) => f.name === i.field)!
    const text = show(i.suggestion, def.type)
    if (i.row === null) editField(i.field!, text)
    else editCell(i.row, i.field!, text)
    focusOn(keyOf(i.field!, i.row))
  }

  const input = (def: FieldDef, key: string, text: string, change: (t: string) => void, label: string) => {
    const problems = issuesAt.get(key) ?? []
    const level = problems.some((p) => p.severity === 'error') ? 'error' : problems.length ? 'warning' : ''
    const v = valueAt(key)
    return (
      <input id={'v-' + key} className={[level, isNumeric(def.type) ? 'num' : ''].join(' ')} value={text} readOnly={!editable} aria-label={label} aria-invalid={level === 'error'}
        title={v?.value ? `${sourceName[v.source] ?? ''}, độ tin cậy ${Math.round(v.confidence * 100)}%` : undefined}
        onFocus={() => setActive(key)} onChange={(e) => change(e.target.value)} />
    )
  }

  return (
    <div className="workspace">
      <section className="paper" aria-label="Tài liệu gốc">
        <div className="tools">
          <a href="#/">Danh sách</a>
          <strong title={doc.fileName}>{doc.fileName}</strong>
          {doc.pageCount > 1 && (
            <span>
              <button onClick={() => setPage((p) => Math.max(1, p - 1))} disabled={page <= 1} aria-label="Trang trước">‹</button> {page}/{doc.pageCount}{' '}
              <button onClick={() => setPage((p) => Math.min(doc.pageCount, p + 1))} disabled={page >= doc.pageCount} aria-label="Trang sau">›</button>
            </span>
          )}
          <span>
            <button onClick={() => setZoom((z) => Math.max(1, z - 0.5))} disabled={zoom <= 1} aria-label="Thu nhỏ">−</button>{' '}
            <button onClick={() => setZoom((z) => Math.min(3, z + 0.5))} disabled={zoom >= 3} aria-label="Phóng to">+</button>
          </span>
          <a href={api.fileUrl(id)}>Tải file gốc</a>
        </div>
        <div className="sheet">
          {doc.pageCount > 0 && !waiting && (
            <div className="page" style={{ width: `${zoom * 100}%` }}>
              <img src={api.pageUrl(id, page)} alt={`Trang ${page} của ${doc.fileName}`} />
              {box?.page === page && <div ref={mark} className="mark" style={{ left: `${box.x * 100}%`, top: `${box.y * 100}%`, width: `${box.w * 100}%`, height: `${box.h * 100}%` }} />}
            </div>
          )}
        </div>
      </section>

      <section className="data" aria-label="Dữ liệu trích xuất">
        {waiting ? <p className="empty">Đang đọc tài liệu…</p> : doc.status === 'failed' ? (
          <div className="empty"><p>{doc.failureReason}</p><button className="primary" onClick={() => reprocess()}>Thử đọc lại</button></div>
        ) : profile && (
          <>
            <div className="kind">
              <label>Loại tài liệu{' '}
                <select value={profile.id} disabled={!editable} onChange={(e) => reprocess(e.target.value)}>
                  {profiles.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
                </select>
              </label>
              <span className={'status ' + doc.status}>{statusName[doc.status]}</span>
            </div>

            {doc.issues.length > 0 && (
              <ul className="issues">
                {[...doc.issues].sort((a, b) => a.severity.localeCompare(b.severity)).map((i, n) => (
                  <li key={n} className={i.severity}>
                    {i.field ? <button className="link" onClick={() => focusOn(keyOf(i.field!, i.row))}>{i.message}</button> : i.message}
                    {i.suggestion && editable && <button className="small" onClick={() => useSuggestion(i)}>Dùng {show(i.suggestion, 'money')}</button>}
                  </li>
                ))}
              </ul>
            )}

            <div className="fields">
              {profile.fields.map((f) => (
                <label key={f.name} className={f.type === 'text' ? 'wide' : ''}>
                  <span>{f.label}{f.required && <i title="Bắt buộc"> *</i>}</span>
                  {input(f, f.name, fields[f.name] ?? '', (t) => editField(f.name, t), f.label)}
                </label>
              ))}
            </div>

            {profile.columns && (
              <>
                <div className="scroll">
                  <table className="ledger edit">
                    <thead><tr>{profile.columns.map((c) => <th key={c.name} className={'c-' + c.type}>{c.label}</th>)}<th><span className="sr">Thao tác</span></th></tr></thead>
                    <tbody>
                      {rows.map((r, i) => (
                        <tr key={i}>
                          {profile.columns!.map((c) => <td key={c.name}>{input(c, keyOf(c.name, i), r[c.name] ?? '', (t) => editCell(i, c.name, t), `Dòng ${i + 1}, ${c.label}`)}</td>)}
                          <td>{editable && <button className="link" aria-label={`Xóa dòng ${i + 1}`} onClick={() => { setRows((x) => x.filter((_, n) => n !== i)); setDirty(true); setActive(null) }}>✕</button>}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
                {editable && <button className="small" onClick={() => { setRows((x) => [...x, { stt: String(x.length + 1) }]); setDirty(true) }}>Thêm dòng</button>}
              </>
            )}

            <details>
              <summary>Lịch sử thay đổi</summary>
              <ol className="log">{doc.history.map((h, i) => <li key={i}><time>{when(h.at)}</time> {actionName[h.action] ?? h.action}{h.detail && `: ${h.detail}`}</li>)}</ol>
            </details>

            <div className="actions">
              {message && <span role="status">{message}</span>}
              {(doc.status === 'review' || doc.status === 'approved') && <button onClick={save} disabled={!dirty || busy}>Lưu</button>}
              {doc.status === 'review' && <button className="primary" onClick={approve} disabled={busy || (!dirty && doc.errorCount > 0)} title={doc.errorCount > 0 ? 'Cần sửa hết lỗi trước khi duyệt' : undefined}>Duyệt</button>}
              {doc.status === 'approved' && !dirty && (mine.length > 0
                ? mine.map((r) => <button key={r.id} className="primary" disabled={busy} title={r.filePath} onClick={() => write(r)}>Ghi vào {r.name}</button>)
                : <a className="primary" href="#/registers">Chọn sổ để ghi</a>)}
            </div>
          </>
        )}
      </section>
    </div>
  )
}

const actionName: Record<string, string> = {
  upload: 'Tải lên', extract: 'Trích xuất', edit: 'Chỉnh sửa', approve: 'Duyệt', export: 'Ghi vào Excel', reprocess: 'Đọc lại', failed: 'Lỗi', ai: 'AI',
}
