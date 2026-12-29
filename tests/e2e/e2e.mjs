// Drives the real application in a real browser: upload, review, correct, approve, export.
// Needs the API on http://localhost:5080 with an empty data folder, and Google Chrome.
import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { copyFileSync, mkdirSync, readdirSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { chromium } from 'playwright-core'

const root = resolve(import.meta.dirname, '../..')
const out = join(root, 'artifacts/e2e')
mkdirSync(out, { recursive: true })
const samples = readdirSync(join(root, 'samples/documents')).map((f) => join(root, 'samples/documents', f))
const base = 'http://localhost:5080'
const get = async (p) => (await fetch(base + '/api' + p)).json()
const step = (t) => console.log('OK  ' + t)

const browser = await chromium.launch({ channel: process.env.CHROME_PATH ? undefined : 'chrome', executablePath: process.env.CHROME_PATH })
const page = await browser.newPage({ viewport: { width: 1440, height: 900 } })
page.setDefaultTimeout(20000)
const problems = []
page.on('pageerror', (e) => problems.push(String(e)))
page.on('dialog', (d) => d.accept())
const shot = (name) => page.screenshot({ path: join(out, name + '.jpg'), type: 'jpeg', quality: 82 })

await page.goto(base)
await page.locator('.empty').waitFor()
await page.setInputFiles('input[type=file]', samples)
await page.waitForFunction((n) => document.querySelectorAll('.ledger tbody tr').length === n && !document.querySelector('.status.queued, .status.processing'), samples.length, { timeout: 120000 })
let docs = await get('/documents')
assert.equal(docs.length, samples.length)
assert.deepEqual(docs.filter((d) => d.status !== 'review'), [])
for (const d of docs) assert.ok(d.fileName.startsWith(d.typeId), `${d.fileName} was classified as ${d.typeId}`)
step(`${docs.length} documents processed and classified`)
assert.ok((await page.locator('.ledger tbody tr').first().boundingBox()).height < 80, 'list rows are too tall')
await shot('01-documents')

await page.setInputFiles('input[type=file]', samples[0])
await page.getByText('trùng hoàn toàn').waitFor()
step('identical file rejected')

const invoice = docs.find((d) => d.fileName === 'invoice_02_poor.jpg')
await page.goto(base + '/#/doc/' + invoice.id)
await page.locator('.page img').waitFor()
await page.waitForFunction(() => document.querySelector('.page img').naturalWidth > 0)
await page.getByLabel('Tổng thanh toán').focus()
await page.locator('.mark').waitFor()
await shot('02-review')
const total = page.getByLabel('Tổng thanh toán')
const good = await total.inputValue()
await total.fill('1.234')
await page.getByRole('button', { name: 'Lưu' }).click()
await page.locator('.issues .error').first().waitFor()
assert.equal((await get('/documents/' + invoice.id)).errorCount > 0, true)
assert.ok(await page.getByRole('button', { name: 'Duyệt' }).isDisabled())
step('wrong total is reported and blocks approval')
await shot('03-error')
await page.getByRole('button', { name: /^Dùng / }).first().click()
assert.equal(await total.inputValue(), good)
await page.getByRole('button', { name: 'Duyệt' }).click()
await page.locator('.status.approved').waitFor()
step('suggested correction applied, document approved')

docs = await get('/documents')
for (const d of docs.filter((x) => x.status === 'review')) {
  const r = await fetch(`${base}/api/documents/${d.id}/approve`, { method: 'POST' })
  if (!r.ok) console.log(`    ${d.fileName}: ${(await r.json()).message}`)
}
const approved = (await get('/documents')).filter((d) => d.status === 'approved')

// The HR case: one leave register on this computer, one new row for every approved request.
const register = join(out, 'theo-doi-nghi-phep.xlsx')
copyFileSync(join(root, 'samples/templates/theo-doi-nghi-phep.xlsx'), register)
const inspect = async () => {
  const response = await fetch(base + '/api/registers/inspect', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ path: register, typeId: 'admin_form' }) })
  assert.equal(response.status, 200)
  return (await response.json()).info
}
assert.equal((await inspect()).lastDataRow, 5)
await page.goto(base + '/#/registers')
await page.getByLabel('Loại tài liệu').selectOption('admin_form')
await page.getByLabel('Đường dẫn file Excel').fill(`"${register}"`)
await page.getByRole('button', { name: 'Mở sổ' }).click()
await page.getByLabel('Tên sổ').fill('Sổ nghỉ phép')
await shot('08-link-register')
await page.getByRole('button', { name: 'Liên kết sổ này' }).click()
await page.getByText('Đã liên kết Sổ nghỉ phép').waitFor()

const openForm = async (file) => {
  await page.goto(base + '/#/doc/' + docs.find((d) => d.fileName === file).id)
  return page.getByRole('button', { name: 'Ghi vào Sổ nghỉ phép' })
}
let button = await openForm('admin_form_02_poor.jpg')
if (process.platform === 'win32') {
  // Excel keeps an open workbook readable for others but not writable.
  const holder = spawn('powershell', ['-NoProfile', '-Command', `$f=[IO.File]::Open('${register}','Open','ReadWrite','Read'); 'held'; Start-Sleep 60`])
  await new Promise((done) => holder.stdout.once('data', done))
  await button.click()
  await page.getByText('Sổ đang được mở trong Excel').waitFor()
  await new Promise((done) => { holder.once('exit', done); holder.kill() })
  assert.equal((await inspect()).lastDataRow, 5)
  step('register open in Excel: clear message, nothing written')
}
await button.click()
await page.getByText('Đã ghi vào Sổ nghỉ phép, dòng 6.').waitFor()
await shot('09-written')
button = await openForm('admin_form_01_digital.pdf')
await button.click()
await page.getByText('Đã ghi vào Sổ nghỉ phép, dòng 7.').waitFor()
button = await openForm('admin_form_01_scan.jpg')
await button.click()
await page.getByText('đã được ghi trước đó').waitFor()
const after = await inspect()
assert.equal(after.lastDataRow, 7)
assert.deepEqual(after.preview.slice(3).map((r) => r[0]), ['1', '2', '3', '4'])
step('two leave requests added to the same register, a second copy refused')
await page.goto(base + '/#/registers')
await page.getByText('Bỏ qua 1 bản trùng').waitFor()
await shot('10-registers')

// An export invoice in Excel goes line by line into a delivery register with macros.
const delivery = join(out, 'delivery.xlsm')
copyFileSync(join(root, 'tests/Idp.Tests/fixtures/register-xlsm.bin'), delivery)
await page.getByRole('button', { name: 'Liên kết sổ khác' }).click()
await page.getByLabel('Loại tài liệu').selectOption('commercial_invoice')
await page.getByLabel('Đường dẫn file Excel').fill(delivery)
await page.getByRole('button', { name: 'Mở sổ' }).click()
await page.getByLabel('Tên sổ').fill('Sổ giao hàng')
await page.getByLabel('Dữ liệu cho cột A Mã kho hàng').selectOption('invoiceNo')
await page.getByLabel('Dữ liệu cho cột E').selectOption('partNo')
await page.getByLabel('Dữ liệu cho cột Q Đơn giá bán').selectOption('unitPrice')
await shot('11-link-xlsm')
await page.getByRole('button', { name: 'Liên kết sổ này' }).click()
await page.getByText('Đã liên kết Sổ giao hàng').waitFor()
const pack = docs.find((d) => d.fileName === 'commercial_invoice_01.xlsx')
await page.goto(base + '/#/doc/' + pack.id)
await page.waitForFunction(() => document.querySelector('.page img')?.naturalWidth > 0)
await page.getByLabel('Dòng 2, Đơn giá').focus()
await page.locator('.mark').waitFor()
await shot('12-excel-input')
await page.getByRole('button', { name: 'Ghi vào Sổ giao hàng' }).click()
await page.getByText('Đã ghi vào Sổ giao hàng, dòng 63 đến 65.').waitFor()
step('Excel invoice written line by line to an .xlsm register')

const cases = [
  ['invoice', 'bang-ke-hoa-don.xlsx', false], ['warehouse_slip', 'nhap-xuat-kho.xlsx', true],
  ['data_table', 'chi-phi-phong-ban.xlsx', true],
]
for (const [type, file, perRow] of cases) {
  const keys = new Set()
  const mine = approved.filter((d) => d.typeId === type && !keys.has(d.duplicateKey) && keys.add(d.duplicateKey))
  assert.ok(mine.length > 0, 'no approved ' + type)
  await page.goto(base + '/#/')
  await page.goto(base + '/#/export')
  await page.getByLabel('Loại tài liệu').selectOption(type)
  if (perRow) await page.getByRole('button', { name: 'Mỗi mặt hàng một dòng' }).click()
  await page.setInputFiles('.file input', join(root, 'samples/templates', file))
  const write = page.getByRole('button', { name: /^Ghi \d+ dòng/ })
  await write.waitFor()
  assert.equal(await page.locator('.picks input:checked').count(), mine.length)
  await page.waitForFunction(() => [...document.querySelectorAll('button')].some((b) => /^Ghi [1-9]/.test(b.textContent) && !b.disabled))
  await write.scrollIntoViewIfNeeded()
  await shot('04-export-' + type)
  await write.click()
  await page.getByRole('heading', { name: /^Đã ghi/ }).waitFor()
  await shot('05-done-' + type)
  const download = page.waitForEvent('download')
  await page.getByRole('link', { name: 'Tải file Excel' }).click()
  await (await download).saveAs(join(out, type + '.xlsx'))
  step(`${type}: ${mine.length} documents exported to ${file}`)
}
await page.goto(base + '/#/history')
await page.waitForFunction(() => document.querySelectorAll('.ledger tbody tr').length === 6)
await shot('06-history')

await page.setViewportSize({ width: 390, height: 844 })
await page.goto(base + '/#/doc/' + docs[0].id)
await page.locator('.fields').waitFor()
await shot('07-mobile')
assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'page scrolls sideways on a phone')

const two = docs.filter((d) => d.fileName.startsWith('invoice_01'))
const books = await get('/workbooks')
const twice = await fetch(base + '/api/exports', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ workbookId: books[0].id, sheet: 'x', headerRow: 1, typeId: 'invoice', mode: 'documents', mapping: { 1: '#' }, documentIds: two.map((d) => d.id) }) })
assert.equal(twice.status, 409)
step('two scans of the same invoice cannot be exported together')

const foreign = await fetch(base + '/api/documents/' + docs[0].id, { method: 'DELETE', headers: { Origin: 'https://example.com' } })
assert.equal(foreign.status, 403)
step('request from another site refused')
assert.deepEqual(problems, [])
await browser.close()
console.log('All end-to-end checks passed.')
