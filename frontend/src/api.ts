export type FieldDef = { name: string; label: string; type: string; required: boolean }
export type Profile = { id: string; name: string; defaultMode: 'documents' | 'rows'; fields: FieldDef[]; columns: FieldDef[] | null }
export type Box = { page: number; x: number; y: number; w: number; h: number }
export type Value = { name: string; value: string | null; confidence: number; source: string; box: Box | null }
export type Issue = { severity: 'error' | 'warning'; code: string; message: string; field: string | null; row: number | null; suggestion: string | null }
export type Status = 'queued' | 'processing' | 'review' | 'approved' | 'exported' | 'failed'
export type DocSummary = {
  id: string; fileName: string; status: Status; typeId: string | null; typeConfidence: number
  errorCount: number; warningCount: number; failureReason: string | null; createdAt: string; processingSeconds: number | null; duplicateKey: string | null
}
export type DocDetail = DocSummary & {
  pageCount: number; fields: Record<string, Value>; rows: Record<string, Value>[]; issues: Issue[]
  history: { action: string; detail: string; at: string }[]
}
export type Workbook = { id: string; fileName: string; sizeBytes: number; parentId: string | null; createdAt: string }
export type SheetColumn = { number: number; letter: string; header: string; suggested: string | null; hasFormula: boolean; prefilled: boolean; sample: string }
export type SheetInfo = { sheet: string; headerRow: number; firstDataRow: number; lastDataRow: number; totalRow: number | null; columns: SheetColumn[]; preview: string[][] }
export type Report = {
  rowsWritten: number; firstRow: number; lastRow: number; rowsInserted: number; formulasBefore: number; formulasAfter: number
  protectedColumns: string[]; changedParts: string[]; unchangedParts: number; notCalculated: string[] | null
}
export type ExportRequest = { workbookId: string; sheet: string; headerRow: number; typeId: string; mode: 'documents' | 'rows'; mapping: Record<number, string>; documentIds: string[] }
export type ExportEntry = { id: string; sheet: string; typeId: string; createdAt: string; resultWorkbookId: string; fileName: string; documents: number; report: Report }
export type Register = { id: string; name: string; filePath: string; sheet: string; typeId: string; mode: 'documents' | 'rows'; lastWrittenAt: string | null; exists: boolean }
export type NewRegister = { name: string; path: string; sheet: string; headerRow: number; typeId: string; mode: 'documents' | 'rows'; mapping: Record<number, string> }
export type SystemInfo = { tesseract: boolean; poppler: boolean; language: boolean; ai: boolean }

async function call<T>(path: string, init?: RequestInit): Promise<T> {
  let response: Response
  try {
    response = await fetch('/api' + path, init)
  } catch {
    throw new Error('Không kết nối được máy chủ. Hãy kiểm tra cửa sổ chạy chương trình còn mở không.')
  }
  if (!response.ok) {
    const body = await response.json().catch(() => null)
    throw new Error(body?.message ?? `Máy chủ trả về lỗi ${response.status}.`)
  }
  const text = await response.text()
  return (text ? JSON.parse(text) : undefined) as T
}

const send = (method: string, body?: unknown): RequestInit =>
  body === undefined ? { method } : { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }

function form(files: File[]): RequestInit {
  const data = new FormData()
  files.forEach((f) => data.append('files', f))
  return { method: 'POST', body: data }
}

export const api = {
  system: () => call<SystemInfo>('/system'),
  profiles: () => call<Profile[]>('/profiles'),
  documents: (q = '') => call<DocSummary[]>('/documents' + (q ? '?q=' + encodeURIComponent(q) : '')),
  document: (id: string) => call<DocDetail>(`/documents/${id}`),
  upload: (files: File[]) => call<{ created: { id: string }[]; rejected: { fileName: string; message: string }[] }>('/documents', form(files)),
  save: (id: string, typeId: string, fields: Record<string, string>, rows: Record<string, string>[]) => call<DocDetail>(`/documents/${id}`, send('PUT', { typeId, fields, rows })),
  approve: (id: string) => call<DocDetail>(`/documents/${id}/approve`, send('POST')),
  reprocess: (id: string, typeId?: string) => call<void>(`/documents/${id}/reprocess${typeId ? '?typeId=' + typeId : ''}`, send('POST')),
  remove: (id: string) => call<void>(`/documents/${id}`, send('DELETE')),
  pageUrl: (id: string, page: number) => `/api/documents/${id}/pages/${page}`,
  fileUrl: (id: string) => `/api/documents/${id}/file`,
  workbooks: () => call<Workbook[]>('/workbooks'),
  uploadWorkbook: (file: File) => call<Workbook>('/workbooks', form([file])),
  sheets: (id: string) => call<string[]>(`/workbooks/${id}/sheets`),
  inspect: (id: string, sheet: string, typeId: string, headerRow?: number) =>
    call<SheetInfo>(`/workbooks/${id}/inspect?` + new URLSearchParams({ sheet, typeId, ...(headerRow ? { headerRow: String(headerRow) } : {}) })),
  workbookUrl: (id: string) => `/api/workbooks/${id}/file`,
  preview: (r: ExportRequest) => call<Record<string, string | null>[]>('/exports/preview', send('POST', r)),
  export: (r: ExportRequest) => call<{ id: string; workbookId: string; report: Report }>('/exports', send('POST', r)),
  registers: () => call<Register[]>('/registers'),
  inspectRegister: (path: string, typeId: string, sheet?: string, headerRow?: number) => call<{ path: string; sheets: string[]; info: SheetInfo }>('/registers/inspect', send('POST', { path, typeId, sheet, headerRow })),
  addRegister: (r: NewRegister) => call<{ id: string }>('/registers', send('POST', r)),
  removeRegister: (id: string) => call<void>(`/registers/${id}`, send('DELETE')),
  writeRegister: (id: string, documentIds: string[]) => call<{ name: string; report: Report }>(`/registers/${id}/write`, send('POST', { documentIds })),
  exports: () => call<ExportEntry[]>('/exports'),
}
