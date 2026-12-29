import { useCallback, useEffect, useMemo, useState } from 'react'
import { api, type DocSummary, type Profile, type Register, type Report, type SheetInfo } from './api'
import { when } from './format'
import { fieldOptions, firstCopies, Mapping, proposeMapping, type Mode } from './Mapping'

export function Registers({ profiles }: { profiles: Profile[] }) {
  const [registers, setRegisters] = useState<Register[] | null>(null)
  const [docs, setDocs] = useState<DocSummary[]>([])
  const [adding, setAdding] = useState(false)
  const [message, setMessage] = useState<{ text: string; bad?: boolean } | null>(null)
  const [busy, setBusy] = useState('')

  const load = useCallback(async () => {
    try {
      const [r, d] = await Promise.all([api.registers(), api.documents()])
      setRegisters(r)
      setDocs(d)
    } catch (e) { setMessage({ text: (e as Error).message, bad: true }) }
  }, [])
  useEffect(() => { void load() }, [load])

  async function write(r: Register, documents: DocSummary[]) {
    setBusy(r.id)
    setMessage(null)
    try {
      const done = await api.writeRegister(r.id, documents.map((d) => d.id))
      setMessage({ text: `Đã ghi ${done.report.rowsWritten} dòng vào ${r.name} (dòng ${done.report.firstRow} đến ${done.report.lastRow}).${missing(done.report)}` })
    } catch (e) { setMessage({ text: (e as Error).message, bad: true }) } finally { setBusy(''); void load() }
  }

  async function remove(r: Register) {
    if (!window.confirm(`Bỏ liên kết với "${r.name}"? File Excel vẫn giữ nguyên.`)) return
    await api.removeRegister(r.id).catch((e: Error) => setMessage({ text: e.message, bad: true }))
    void load()
  }

  const ready = docs.filter((d) => d.status === 'approved')
  const fresh = firstCopies(ready, docs.filter((d) => d.status === 'exported'))

  if (!registers) return message ? <p className="banner" role="alert">{message.text}</p> : null
  return (
    <div className="export">
      <div className="bar">
        <h1>Sổ theo dõi</h1>
        {!adding && registers.length > 0 && <button onClick={() => setAdding(true)}>Liên kết sổ khác</button>}
      </div>
      {message && <p className={message.bad ? 'banner' : 'banner good'} role={message.bad ? 'alert' : 'status'}>{message.text}</p>}
      {registers.length > 0 && (
        <div className="scroll">
          <table className="ledger">
            <thead><tr><th>Sổ</th><th>Loại tài liệu</th><th>File trên máy</th><th>Ghi lần cuối</th><th>Đang chờ ghi</th><th><span className="sr">Thao tác</span></th></tr></thead>
            <tbody>
              {registers.map((r) => {
                const all = ready.filter((d) => d.typeId === r.typeId)
                const waiting = all.filter((d) => fresh.has(d.id))
                return (
                  <tr key={r.id}>
                    <td className="name">{r.name}</td>
                    <td>{profiles.find((p) => p.id === r.typeId)?.name}</td>
                    <td className="path">{r.filePath}{!r.exists && <><br /><span className="bad">Không tìm thấy file</span></>}</td>
                    <td className="quiet">{r.lastWrittenAt ? when(r.lastWrittenAt) : 'Chưa ghi'}</td>
                    <td>{waiting.length > 0 ? <button className="primary" disabled={!!busy || !r.exists} onClick={() => void write(r, waiting)}>{busy === r.id ? 'Đang ghi…' : `Ghi ${waiting.length} tài liệu`}</button> : 'Không có'}{all.length > waiting.length && <div className="quiet">Bỏ qua {all.length - waiting.length} bản trùng</div>}</td>
                    <td><button className="link" onClick={() => void remove(r)}>Bỏ liên kết</button></td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      )}
      {(adding || registers.length === 0) && <Add profiles={profiles} onCancel={registers.length > 0 ? () => setAdding(false) : undefined} onDone={(name) => { setAdding(false); setMessage({ text: `Đã liên kết ${name}. Từ giờ, sau khi duyệt tài liệu bạn có thể ghi thẳng vào sổ này.` }); void load() }} />}
    </div>
  )
}

/** Formulas that could not be calculated outside Excel are named, never silently left empty. */
export const missing = (r: Report) => r.notCalculated?.length ? ` Có ${r.notCalculated.length} công thức chưa tính được ở đây, hãy mở sổ và kiểm tra: ${r.notCalculated.slice(0, 5).join(', ')}.` : ''

function Add({ profiles, onDone, onCancel }: { profiles: Profile[]; onDone: (name: string) => void; onCancel?: () => void }) {
  const [path, setPath] = useState('')
  const [name, setName] = useState('')
  const [typeId, setTypeId] = useState('')
  const [mode, setMode] = useState<Mode>('documents')
  const [sheets, setSheets] = useState<string[]>([])
  const [info, setInfo] = useState<SheetInfo | null>(null)
  const [mapping, setMapping] = useState<Record<number, string>>({})
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  const profile = profiles.find((p) => p.id === typeId)
  const options = useMemo(() => fieldOptions(profile, mode), [profile, mode])
  useEffect(() => { if (info) setMapping(proposeMapping(info, options)) }, [info, options])

  async function open(sheet?: string, headerRow?: number, type = typeId) {
    setError('')
    setBusy(true)
    try {
      const r = await api.inspectRegister(path, type, sheet, headerRow)
      setPath(r.path)
      setSheets(r.sheets)
      setInfo(r.info)
      setName((n) => n || r.path.split(/[\\/]/).pop()!.replace(/\.xls[xm]$/i, ''))
    } catch (e) { setInfo(null); setError((e as Error).message) } finally { setBusy(false) }
  }

  async function save() {
    setBusy(true)
    setError('')
    try {
      await api.addRegister({ name, path, sheet: info!.sheet, headerRow: info!.headerRow, typeId, mode, mapping })
      onDone(name)
    } catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }

  return (
    <section className="panel">
      <h2>Liên kết một file Excel có sẵn</h2>
      <p>Tài liệu đã duyệt sẽ được thêm thành dòng mới ngay trong file này. Hệ thống giữ một bản sao trước mỗi lần ghi.</p>
      {error && <p className="banner" role="alert">{error}</p>}
      <form className="linkform" onSubmit={(e) => { e.preventDefault(); void open() }}>
        <label>Loại tài liệu
          <select value={typeId} required onChange={(e) => { setTypeId(e.target.value); setMode(profiles.find((p) => p.id === e.target.value)?.defaultMode ?? 'documents'); if (info) void open(info.sheet, undefined, e.target.value) }}>
            <option value="" disabled>Chọn loại</option>
            {profiles.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
          </select>
        </label>
        <label className="grow">Đường dẫn file Excel
          <input value={path} required placeholder="D:\NhanSu\theo-doi-nghi-phep.xlsx" onChange={(e) => { setPath(e.target.value); setInfo(null) }} />
        </label>
        <button className={info ? '' : 'primary'} disabled={busy || !typeId || !path}>Mở sổ</button>
        {onCancel && <button type="button" onClick={onCancel}>Hủy</button>}
      </form>
      {!info && <p className="quiet">Lấy đường dẫn: giữ phím Shift, bấm chuột phải vào file, chọn “Copy as path” (Sao chép dưới dạng đường dẫn), rồi dán vào đây.</p>}
      {info && (
        <>
          <div className="bar">
            <label>Tên sổ <input value={name} onChange={(e) => setName(e.target.value)} /></label>
            {sheets.length > 1 && <label>Trang tính <select value={info.sheet} onChange={(e) => void open(e.target.value)}>{sheets.map((s) => <option key={s}>{s}</option>)}</select></label>}
            {profile?.columns && (
              <div className="filters" role="group" aria-label="Cách ghi">
                <button type="button" aria-pressed={mode === 'documents'} onClick={() => setMode('documents')}>Mỗi tài liệu một dòng</button>
                <button type="button" aria-pressed={mode === 'rows'} onClick={() => setMode('rows')}>Mỗi mặt hàng một dòng</button>
              </div>
            )}
          </div>
          <Mapping info={info} options={options} mapping={mapping} onChange={setMapping} onHeaderRow={(n) => void open(info.sheet, n)} />
          <div className="actions"><button className="primary" disabled={busy || !name.trim() || Object.keys(mapping).length === 0} onClick={save}>Liên kết sổ này</button></div>
        </>
      )}
    </section>
  )
}
