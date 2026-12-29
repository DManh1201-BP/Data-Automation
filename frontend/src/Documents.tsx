import { useCallback, useEffect, useRef, useState, type DragEvent } from 'react'
import { api, type DocSummary, type Profile, type Status } from './api'
import { statusName, when } from './format'

const filters: (Status | '')[] = ['', 'review', 'approved', 'exported', 'failed']

export function Documents({ profiles }: { profiles: Profile[] }) {
  const [docs, setDocs] = useState<DocSummary[] | null>(null)
  const [filter, setFilter] = useState<Status | ''>('')
  const [type, setType] = useState('')
  const [query, setQuery] = useState('')
  const [messages, setMessages] = useState<string[]>([])
  const [uploading, setUploading] = useState(false)
  const [over, setOver] = useState(false)
  const input = useRef<HTMLInputElement>(null)

  const load = useCallback(() => api.documents(query).then(setDocs).catch((e: Error) => setMessages([e.message])), [query])
  useEffect(() => {
    const t = setTimeout(load, 200)
    return () => clearTimeout(t)
  }, [load])

  const busy = docs?.some((d) => d.status === 'queued' || d.status === 'processing')
  useEffect(() => {
    if (!busy) return
    const t = setInterval(load, 1200)
    return () => clearInterval(t)
  }, [busy, load])

  async function upload(files: File[]) {
    if (files.length === 0) return
    setUploading(true)
    setMessages([])
    try {
      const problems: string[] = []
      // One request per file keeps each one under the upload limit.
      for (const f of files) {
        try {
          problems.push(...(await api.upload([f])).rejected.map((r) => r.message))
        } catch (e) {
          problems.push(`${f.name}: ${(e as Error).message}`)
        }
      }
      setMessages(problems)
      await load()
    } finally {
      setUploading(false)
    }
  }

  function drop(e: DragEvent) {
    e.preventDefault()
    setOver(false)
    void upload([...e.dataTransfer.files])
  }

  async function remove(d: DocSummary) {
    if (!window.confirm(`Xóa "${d.fileName}" cùng dữ liệu đã trích xuất?`)) return
    await api.remove(d.id).catch((e: Error) => setMessages([e.message]))
    void load()
  }

  const count = (s: Status | '') => docs?.filter((d) => !s || d.status === s).length ?? 0
  const shown = docs?.filter((d) => (!filter || d.status === filter) && (!type || d.typeId === type)) ?? []

  return (
    <>
      <div className={'drop' + (over ? ' over' : '')} onDragOver={(e) => { e.preventDefault(); setOver(true) }} onDragLeave={() => setOver(false)} onDrop={drop}>
        <div>
          <h1>Tải tài liệu lên</h1>
          <p>Kéo thả hoặc chọn nhiều file cùng lúc: PDF, ảnh, Excel (.xlsx, .xlsm, .xls, .xlsb), Word (.docx) hoặc CSV, tối đa 25 MB mỗi file.</p>
        </div>
        <button className="primary" disabled={uploading} onClick={() => input.current?.click()}>{uploading ? 'Đang tải lên…' : 'Chọn file'}</button>
        <input ref={input} type="file" multiple hidden accept=".pdf,.png,.jpg,.jpeg,.webp,.bmp,.xlsx,.xlsm,.xls,.xlsb,.docx,.csv,.tsv" aria-label="Chọn tài liệu" onChange={(e) => { void upload([...(e.target.files ?? [])]); e.target.value = '' }} />
      </div>
      {messages.length > 0 && <ul className="banner" role="alert">{messages.map((m) => <li key={m}>{m}</li>)}</ul>}

      <div className="bar">
        <div className="filters" role="group" aria-label="Lọc theo trạng thái">
          {filters.map((f) => (
            <button key={f} aria-pressed={filter === f} onClick={() => setFilter(f)}>{f ? statusName[f] : 'Tất cả'} <b>{count(f)}</b></button>
          ))}
        </div>
        <select value={type} onChange={(e) => setType(e.target.value)} aria-label="Loại tài liệu">
          <option value="">Mọi loại tài liệu</option>
          {profiles.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
        </select>
        <input type="search" placeholder="Tìm tên file, số hóa đơn, MST…" value={query} onChange={(e) => setQuery(e.target.value)} aria-label="Tìm kiếm" />
      </div>

      {docs && shown.length === 0 ? (
        <p className="empty">{docs.length === 0 && !query ? 'Chưa có tài liệu nào. Tải file đầu tiên lên để bắt đầu.' : 'Không có tài liệu nào khớp với bộ lọc.'}</p>
      ) : (
        <div className="scroll">
          <table className="ledger">
            <thead><tr><th>Tài liệu</th><th>Loại</th><th>Trạng thái</th><th>Cần xem lại</th><th>Tải lên lúc</th><th><span className="sr">Thao tác</span></th></tr></thead>
            <tbody>
              {shown.map((d) => (
                <tr key={d.id}>
                  <td className="name">{d.status === 'queued' || d.status === 'processing' ? d.fileName : <a href={'#/doc/' + d.id}>{d.fileName}</a>}</td>
                  <td>{profiles.find((p) => p.id === d.typeId)?.name ?? ''}</td>
                  <td><span className={'status ' + d.status}>{statusName[d.status]}</span></td>
                  <td>
                    {d.status === 'failed' ? <span className="bad">{d.failureReason}</span>
                      : d.errorCount + d.warningCount === 0 ? (d.status === 'review' ? 'Không có vấn đề' : '')
                      : <>{d.errorCount > 0 && <span className="bad">{d.errorCount} lỗi</span>}{d.errorCount > 0 && d.warningCount > 0 && ', '}{d.warningCount > 0 && `${d.warningCount} cảnh báo`}</>}
                  </td>
                  <td className="quiet">{when(d.createdAt)}</td>
                  <td>{d.status !== 'processing' && <button className="link" onClick={() => void remove(d)} aria-label={`Xóa ${d.fileName}`}>Xóa</button>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </>
  )
}
