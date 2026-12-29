import type { Status } from './api'

const numeric = new Set(['money', 'number', 'integer', 'percent'])
export const isNumeric = (type: string) => numeric.has(type)

/** Canonical value (1250000.5, 2026-01-31) to what people in Vietnam write. */
export function show(value: string | null | undefined, type: string): string {
  if (!value) return ''
  if (isNumeric(type) && /^-?\d+(\.\d+)?$/.test(value)) {
    const [whole, fraction] = value.split('.')
    return whole.replace(/\B(?=(\d{3})+$)/g, '.') + (fraction ? ',' + fraction : '')
  }
  const d = type === 'date' && /^(\d{4})-(\d{2})-(\d{2})$/.exec(value)
  return d ? `${d[3]}/${d[2]}/${d[1]}` : value
}

/** The reverse of show(). Text that cannot be read is returned unchanged so the server can report it. */
export function read(text: string, type: string): string {
  const s = text.trim()
  if (isNumeric(type)) {
    let n = s.replace(/[\s₫đ%]/gi, '')
    if (n.includes(',')) n = n.replace(/\./g, '').replace(',', '.')
    else if (/^-?[1-9]\d{0,2}(\.\d{3})+$/.test(n)) n = n.replace(/\./g, '')
    return /^-?\d+(\.\d+)?$/.test(n) ? n : s
  }
  const d = type === 'date' && /^(\d{1,2})[/.-](\d{1,2})[/.-](\d{4})$/.exec(s)
  return d ? `${d[3]}-${d[2].padStart(2, '0')}-${d[1].padStart(2, '0')}` : s
}

export const statusName: Record<Status, string> = {
  queued: 'Chờ xử lý', processing: 'Đang đọc', review: 'Chờ kiểm tra', approved: 'Đã duyệt', exported: 'Đã ghi Excel', failed: 'Không đọc được',
}

export const sourceName: Record<string, string> = {
  text: 'Đọc trực tiếp từ PDF', ocr: 'Nhận dạng từ ảnh', sheet: 'Lấy từ ô trong file', lookup: 'Tra từ trang khác trong file', sequence: 'Suy ra từ thứ tự dòng', reread: 'Đọc lại và khớp phép tính', ai: 'AI đề xuất', user: 'Người dùng nhập',
}

export const when = (iso: string) => new Date(iso).toLocaleString('vi-VN', { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' })
