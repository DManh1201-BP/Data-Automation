import { useEffect, useState } from 'react'
import { api, type Profile, type SystemInfo } from './api'
import { Documents } from './Documents'
import { ExportPage } from './ExportPage'
import { History } from './History'
import { Registers } from './Registers'
import { Review } from './Review'

function useRoute() {
  const [hash, setHash] = useState(window.location.hash)
  useEffect(() => {
    const update = () => setHash(window.location.hash)
    window.addEventListener('hashchange', update)
    return () => window.removeEventListener('hashchange', update)
  }, [])
  return hash.replace(/^#\/?/, '').split('/')
}

const tabs = [
  { path: '', name: 'Tài liệu' },
  { path: 'registers', name: 'Sổ theo dõi' },
  { path: 'export', name: 'Xuất bản sao' },
  { path: 'history', name: 'Lịch sử ghi' },
]

export function App() {
  const [page, id] = useRoute()
  const [profiles, setProfiles] = useState<Profile[] | null>(null)
  const [system, setSystem] = useState<SystemInfo | null>(null)
  const [error, setError] = useState('')

  useEffect(() => {
    Promise.all([api.profiles(), api.system()])
      .then(([p, s]) => { setProfiles(p); setSystem(s) })
      .catch((e: Error) => setError(e.message))
  }, [])

  const current = page === 'doc' ? '' : page
  return (
    <>
      <header className="top">
        <a className="brand" href="#/">Nhập liệu tự động</a>
        <nav aria-label="Trang chính">
          {tabs.map((t) => (
            <a key={t.path} href={'#/' + t.path} aria-current={current === t.path ? 'page' : undefined}>{t.name}</a>
          ))}
        </nav>
        {system?.ai && <span className="hint">Đang bật AI hỗ trợ</span>}
      </header>
      {system && !(system.tesseract && system.poppler && system.language) && (
        <p className="banner" role="alert">
          Máy chưa có đủ công cụ nhận dạng ({[!system.tesseract && 'Tesseract', !system.poppler && 'Poppler', !system.language && 'dữ liệu tiếng Việt'].filter(Boolean).join(', ')}). Hãy chạy scripts/setup.bat rồi mở lại chương trình.
        </p>
      )}
      <main>
        {error && <p className="banner" role="alert">{error}</p>}
        {profiles && (page === 'doc' && id ? <Review key={id} id={id} profiles={profiles} />
          : page === 'export' ? <ExportPage profiles={profiles} />
          : page === 'registers' ? <Registers profiles={profiles} />
          : page === 'history' ? <History profiles={profiles} />
          : <Documents profiles={profiles} />)}
      </main>
    </>
  )
}
