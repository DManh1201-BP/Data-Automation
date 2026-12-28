import { useEffect, useState } from 'react'
import { api, type ExportEntry, type Profile } from './api'
import { when } from './format'

export function History({ profiles }: { profiles: Profile[] }) {
  const [list, setList] = useState<ExportEntry[] | null>(null)
  const [error, setError] = useState('')
  useEffect(() => { api.exports().then(setList).catch((e: Error) => setError(e.message)) }, [])
  if (error) return <p className="banner" role="alert">{error}</p>
  if (list?.length === 0) return <p className="empty">Chưa có lần xuất nào.</p>
  return (
    <>
      <h1>Lịch sử xuất</h1>
      <div className="scroll">
        <table className="ledger">
          <thead><tr><th>Thời gian</th><th>File Excel</th><th>Trang tính</th><th>Loại</th><th className="num">Tài liệu</th><th className="num">Dòng đã ghi</th><th><span className="sr">Thao tác</span></th></tr></thead>
          <tbody>
            {list?.map((e) => (
              <tr key={e.id}>
                <td className="quiet">{when(e.createdAt)}</td><td className="name">{e.fileName}</td><td>{e.sheet}</td><td>{profiles.find((p) => p.id === e.typeId)?.name}</td>
                <td className="num">{e.documents}</td><td className="num">{e.report.rowsWritten}</td><td><a href={api.workbookUrl(e.resultWorkbookId)}>Tải về</a></td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </>
  )
}
