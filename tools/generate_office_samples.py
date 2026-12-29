"""Builds invented Excel, Word and CSV inputs, and a macro-enabled register with the difficulties found in real ones:
helper and hidden sheets, unused numbered lines, columns without heading, rows prepared far ahead, shared formulas,
links to a workbook that is not there. Needs openpyxl and python-docx; .xls is made with LibreOffice.
Usage: python tools/generate_office_samples.py"""
import datetime as dt, re, shutil, subprocess, sys, zipfile
from openpyxl import Workbook
from openpyxl.styles import Font
D, T = "samples/documents", "samples/templates"
ITEMS = [("900100001_02", "PO7-10000001-1", "MD100A", "CONTROL BOARD 18V \\ SAMPLE A", 200, 4.8989), ("900100002_05", "PO7-10000002-1", "MD200B", "CONTROL BOARD 40V \\ SAMPLE B", 10000, 4.384), ("900100003_01", "PO7-10000003-2", "MD300C", "LED BOARD \\ SAMPLE C", 35, 0.952)]

def invoice(ws, number, date, items, label=False):
    ws["A1"] = "SAMPLE ELECTRONICS (VIETNAM) CO., LTD"; ws["A7"] = "INVOICE"; ws["A8"] = "To: EXAMPLE TRADING LIMITED"; ws["G8"] = f"INV NO: {number}" if label else number
    ws["G9"] = f"DATE: {date}"; ws["A10"] = "Consignee: Example Distribution Centre"; ws["A12"] = "Tax ID : 0000000000"
    for c, h in enumerate(["No.", "PART.No", "PO ", "LG No", "DESCRIPTION", "Q'TY", "UNIT", "UNIT PRICE\n(USD)", "AMOUNT\n(USD)"], 1): ws.cell(13, c, h).font = Font(bold=True)
    ws["H14"] = "DAP EXAMPLE"
    for i in range(20):
        r = 15 + i; ws.cell(r, 1, f"{i+1:02d}"); ws.cell(r, 7, "PCE")
        if i < len(items):
            for c, v in zip((2, 3, 4, 5, 6, 8), items[i]): ws.cell(r, c, v)
            ws.cell(r, 9, round(items[i][4] * items[i][5] + 1e-9, 2)); ws.cell(r, 11, items[i][0][:9])
        else:
            ws.cell(r, 5, " "); ws.cell(r, 9, 0); ws.row_dimensions[r].hidden = True
    ws["A35"] = "TOTAL"; ws["F35"] = sum(x[4] for x in items); ws["I35"] = round(sum(round(x[4] * x[5] + 1e-9, 2) for x in items), 2)
    ws["A36"] = "ORIGIN: MADE IN VIETNAM"; ws["F37"] = "SAMPLE ELECTRONICS"

wb = Workbook(); old = wb.active; old.title = "Invoice old"; old.sheet_state = "hidden"
invoice(old, "SMP5-20240101-1", "01 JANUARY 2024", ITEMS[:1])
ws = wb.create_sheet("Invoice"); invoice(ws, "SMP5-20261226-6", "26 DEC 2026", ITEMS, label=True)
cat = wb.create_sheet("Catalog"); cat.append(["Code", "Name", "Quantity"]); [cat.append([f"C{i}", f"Sample item {i}", i]) for i in range(1, 200)]
wb.active = 1; wb.save(f"{D}/commercial_invoice_01.xlsx")

wb = Workbook(); ws = wb.active; ws.title = "Phiếu"
for r in [["Đơn vị:", "Công ty TNHH Thương mại Sao Mẫu"], [None, "PHIẾU NHẬP KHO"], ["Số phiếu:", "PNK0321"], ["Ngày:", dt.date(2026, 11, 3)], ["Người giao:", "Trần Minh Hà"], ["Lý do:", "Nhập hàng theo hợp đồng"], ["Kho:", "Kho Tổng"], [],
          ["STT", "Tên hàng hóa", "Mã số", "Đơn vị tính", "Số lượng", "Đơn giá", "Thành tiền"], [1, "Giấy in A4", "VT101", "Ream", 20, 78000, 1560000], [2, "Bút bi", "VT102", "Cây", 100, 4500, 450000], [None, "Tổng cộng", None, None, None, None, 2010000]]: ws.append(r)
ws["B4"].number_format = "dd/mm/yyyy"; wb.save("/tmp/warehouse_slip_office.xlsx")
subprocess.run(["soffice", "--headless", "--convert-to", "xls:MS Excel 97", "--outdir", "/tmp", "/tmp/warehouse_slip_office.xlsx"], check=True, capture_output=True); shutil.copy("/tmp/warehouse_slip_office.xls", f"{D}/warehouse_slip_03.xls")

import docx
d = docx.Document(); d.add_paragraph("CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM"); d.add_paragraph("Độc lập - Tự do - Hạnh phúc"); d.add_heading("ĐƠN XIN NGHỈ PHÉP", 1); d.add_paragraph("Kính gửi: Phòng Nhân sự")
for t in ["Họ và tên: Lê Thu Trang", "Ngày sinh: 14/02/1995", "Số CCCD: 001195000321", "Số điện thoại: 0912000321"]: d.add_paragraph(t)
t = d.add_table(rows=0, cols=2)
for a, b in [("Chức vụ", "Chuyên viên"), ("Phòng ban", "Kế toán"), ("Từ ngày", "05/01/2027"), ("Đến ngày", "07/01/2027"), ("Lý do", "Khám sức khỏe định kỳ")]: c = t.add_row().cells; c[0].text = a; c[1].text = b
d.save(f"{D}/admin_form_03.docx")

open(f"{D}/data_table_03.csv", "w", encoding="utf-8-sig", newline="").write('Đơn vị:;Công ty Cổ phần Bình Minh Giả Định\r\nKỳ báo cáo:;Tháng 11/2026\r\nBÁO CÁO CHI PHÍ;\r\nSTT;Phòng ban;Kế hoạch;Thực hiện;Chênh lệch\r\n1;Kế toán;120.000.000;118.500.000;-1.500.000\r\n2;"Kinh doanh; tiếp thị";300.000.000;312.000.000;12.000.000\r\nTổng cộng;;420.000.000;430.500.000;10.500.000\r\n')

# register: 60 real rows, 40 prepared rows
wb = Workbook(); ws = wb.active; ws.title = "Giao hang"
ws["P1"] = "=SUBTOTAL(9,P3:P18806)"; ws["U1"] = "=SUBTOTAL(9,U3:U18806)"
for c, h in {"A": "Mã kho hàng", "B": "Mã hàng", "F": "Mã hàng", "H": "Tên hàng ", "I": "Ngày giao hàng", "J": "PO NO", "K": "Item No", "L": "Delivery NO", "M": "SL thực nhận", "N": "Chưa giao", "O": "Mã đơn vị tính", "P": "Số lượng", "Q": "Đơn giá bán", "V": "Ngày tờ khai", "W": "INVOICE"}.items(): ws[f"{c}2"] = h
total = amount = 0
for i in range(60):
    r = 3 + i; q, p = 100 + i, 1.25 + i / 100; total += q; amount += q * p
    for c, v in {"A": f"SMP5-202611{1+i%28:02d}-1", "C": 300000000000 + i, "D": f"1101-{i:06d}", "E": f"9000{i:05d}_01", "F": f"TTI-1101-{i:06d}", "H": f"Hàng mẫu {i}", "J": f"PO7-2000{i:04d}-1", "O": "PCS", "P": q, "Q": p, "V": dt.date(2026, 11, 1 + i % 28)}.items(): ws[f"{c}{r}"] = v
    ws[f"M{r}"] = "=60+40" if i % 3 else 100
    ws[f"W{r}"] = f"=INDEX([1]Data!$B$1:$B$90,MATCH(A{r},[1]Data!$A$1:$A$90,0))"
for r in range(3, 103):
    ws[f"B{r}"] = f"=CONCATENATE(D{r},C{r})" if r < 63 else None
    ws[f"K{r}"] = f"=E{r}"; ws[f"N{r}"] = f'=IF(P{r}-M{r}=0,"finish",P{r}-M{r})'; ws[f"U{r}"] = f"=P{r}*Q{r}"; ws[f"O{r}"] = "PCS"
ws.auto_filter.ref = "A2:W102"; ws.freeze_panes = "C3"
wb.create_sheet("Nhap")["A7"] = "Invoice"; wb.save("/tmp/reg.xlsx")
z = zipfile.ZipFile("/tmp/reg.xlsx"); parts = {n: z.read(n) for n in z.namelist()}
s = parts["xl/worksheets/sheet1.xml"].decode()
def val(m):  # stored results, as Excel leaves them; K, N, U become shared formulas
    ref, attrs, f = m[1], m[2], m[3]; col, r = re.match(r"([A-Z]+)(\d+)", ref).groups(); r = int(r); i = r - 3; real = r < 63
    if ref == "P1": v, t = total, ""
    elif ref == "U1": v, t = repr(amount), ""
    elif col == "B": v, t = f"1101-{i:06d}{300000000000+i}", ' t="str"'
    elif col == "K": v, t = (f"9000{i:05d}_01", ' t="str"') if real else (0, "")
    elif col == "N": d_ = (100 + i) - 100; v, t = ((d_, "") if d_ else ("finish", ' t="str"')) if real else ("finish", ' t="str"')
    elif col == "U": v, t = (repr((100 + i) * (1.25 + i / 100)) if real else 0), ""
    elif col == "M": v, t = 100, ""
    else: v, t = f"KEEP{i}", ' t="str"'
    si = {"K": 0, "N": 1, "U": 2}.get(col)
    fx = f"<f>{f}</f>" if si is None or r < 3 else (f'<f t="shared" ref="{col}3:{col}102" si="{si}">{f}</f>' if r == 3 else f'<f t="shared" si="{si}"/>')
    attrs = re.sub(r' t="\w+"', "", attrs); return f'<c r="{ref}"{attrs}{t}>{fx}<v>{v}</v></c>'
s = re.sub(r'<c r="([A-Z]+\d+)"([^>]*)><f>(.*?)</f><v ?/?>(?:</v>)?</c>', val, s); assert "KEEP59" in s and 't="shared"' in s
parts["xl/worksheets/sheet1.xml"] = s.encode()
ct = parts["[Content_Types].xml"].decode().replace("spreadsheetml.sheet.main+xml", "X", 1).replace("application/vnd.openxmlformats-officedocument.X", "application/vnd.ms-excel.sheet.macroEnabled.main+xml")
ct = ct.replace("</Types>", '<Default Extension="bin" ContentType="application/vnd.ms-office.vbaProject"/><Override PartName="/xl/externalLinks/externalLink1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.externalLink+xml"/></Types>')
parts["[Content_Types].xml"] = ct.encode()
rel = parts["xl/_rels/workbook.xml.rels"].decode(); O = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
parts["xl/_rels/workbook.xml.rels"] = rel.replace("</Relationships>", f'<Relationship Id="rIdX" Type="{O}/externalLink" Target="externalLinks/externalLink1.xml"/><Relationship Id="rIdV" Type="http://schemas.microsoft.com/office/2006/relationships/vbaProject" Target="vbaProject.bin"/></Relationships>').encode()
w = parts["xl/workbook.xml"].decode(); w = w.replace("</sheets>", f'</sheets><externalReferences><externalReference xmlns:r="{O}" r:id="rIdX"/></externalReferences>'); w = re.sub(r"<calcPr[^>]*/>", '<calcPr calcId="191029"/>', w); parts["xl/workbook.xml"] = w.encode()
parts["xl/externalLinks/externalLink1.xml"] = f'<?xml version="1.0" encoding="UTF-8" standalone="yes"?><externalLink xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><externalBook xmlns:r="{O}" r:id="rId1"><sheetNames><sheetName val="Data"/></sheetNames></externalBook></externalLink>'.encode()
parts["xl/externalLinks/_rels/externalLink1.xml.rels"] = f'<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{O}/externalLinkPath" Target="missing.xlsx" TargetMode="External"/></Relationships>'.encode()
parts["xl/vbaProject.bin"] = b"placeholder, not a real macro project " * 40
# Kept with a neutral ending: it is a test fixture, not a file to open in Excel.
with zipfile.ZipFile("tests/Idp.Tests/fixtures/register-xlsm.bin", "w", zipfile.ZIP_DEFLATED) as o:
    for n, b in parts.items(): o.writestr(n, b)
print("ok", total, amount)
