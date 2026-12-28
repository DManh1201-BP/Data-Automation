"""Builds the sample Excel templates used by the demo and by the automated tests."""
import sys
from openpyxl import Workbook
from openpyxl.chart import BarChart, Reference
from openpyxl.comments import Comment
from openpyxl.formatting.rule import CellIsRule, DataBarRule
from openpyxl.styles import Font, PatternFill, Border, Side, Alignment
from openpyxl.workbook.defined_name import DefinedName
from openpyxl.worksheet.datavalidation import DataValidation
from openpyxl.worksheet.table import Table, TableStyleInfo
import datetime as dt
OUT = sys.argv[1]
thin = Side(style="thin", color="999999"); box = Border(thin, thin, thin, thin)
head = PatternFill("solid", fgColor="1F4E78"); white = Font(bold=True, color="FFFFFF", name="Times New Roman", size=12); body = Font(name="Times New Roman", size=12)

def header(ws, row, names, widths):
    for c, (n, w) in enumerate(zip(names, widths), 1):
        x = ws.cell(row, c, n); x.fill = head; x.font = white; x.border = box; x.alignment = Alignment(horizontal="center", vertical="center", wrap_text=True)
        ws.column_dimensions[x.column_letter].width = w
    ws.row_dimensions[row].height = 32

def style(ws, r, fmts):
    for c, f in enumerate(fmts, 1):
        x = ws.cell(r, c); x.font = body; x.border = box
        if f: x.number_format = f

# 1. Purchase ledger: title, prepared blank rows, total row, signature block, chart, second sheet with cross-sheet formulas
wb = Workbook(); ws = wb.active; ws.title = "Bảng kê"
ws.merge_cells("A1:J1"); ws["A1"] = "BẢNG KÊ HÓA ĐƠN MUA VÀO"; ws["A1"].font = Font(bold=True, size=16, name="Times New Roman"); ws["A1"].alignment = Alignment(horizontal="center")
ws["A2"] = "Đơn vị: Công ty Mẫu (dữ liệu giả lập)"
N = ["STT", "Số hóa đơn", "Ký hiệu", "Ngày lập", "Tên người bán", "MST bên bán", "Tiền trước thuế", "Thuế suất (%)", "Tiền thuế", "Tổng thanh toán"]
header(ws, 4, N, [6, 14, 12, 13, 46, 16, 18, 10, 16, 18])
F = ["0", "@", "@", "dd/mm/yyyy", None, "@", "#,##0", "0", "#,##0", "#,##0"]
rows = [(1, "00000101", "1C26TAA", dt.date(2026, 1, 5), "Công ty TNHH Mẫu Một", "0301234560", 12000000, 10), (2, "00000102", "1C26TAA", dt.date(2026, 1, 9), "Công ty Cổ phần Mẫu Hai", "0309876540", 5500000, 8)]
for i in range(5):
    r = 5 + i; style(ws, r, F)
    if i < len(rows):
        for c, v in enumerate(rows[i], 1): ws.cell(r, c, v)
    ws.cell(r, 9, f"=ROUND(G{r}*H{r}/100,0)"); ws.cell(r, 10, f"=G{r}+I{r}")
style(ws, 10, F); ws["A10"] = "Tổng cộng"; ws.merge_cells("A10:F10")
for c in "GIJ": ws[f"{c}10"] = f"=SUM({c}5:{c}9)"
for c in "ABCDEFGHIJ": ws[f"{c}10"].font = Font(bold=True, name="Times New Roman", size=12)
ws["B13"] = "Người lập"; ws["I13"] = "Kế toán trưởng"; ws["I14"] = "(Ký, ghi rõ họ tên)"
ws["J4"].comment = Comment("Cột này được tính tự động.", "Mẫu")
ws.conditional_formatting.add("J5:J9", CellIsRule(operator="greaterThan", formula=["$J$10*0.5"], fill=PatternFill("solid", bgColor="FCE4D6")))
dv = DataValidation(type="list", formula1='"0,5,8,10"'); dv.add("H5:H9"); ws.add_data_validation(dv)
ws.freeze_panes = "A5"; ws.auto_filter.ref = "A4:J9"
wb.defined_names["TongMuaVao"] = DefinedName("TongMuaVao", attr_text="'Bảng kê'!$J$10")
ch = BarChart(); ch.title = "Giá trị theo hóa đơn"; ch.add_data(Reference(ws, min_col=10, min_row=4, max_row=9), titles_from_data=True); ch.set_categories(Reference(ws, min_col=2, min_row=5, max_row=9)); ch.height = 7; ch.width = 18; ws.add_chart(ch, "B17")
s = wb.create_sheet("Tổng hợp"); s["A1"] = "Tổng tiền mua vào"; s["B1"] = "=TongMuaVao"; s["A2"] = "Số hóa đơn"; s["B2"] = "=COUNTA('Bảng kê'!B5:B9)"; s["A3"] = "Giá trị lớn nhất"; s["B3"] = "=MAX('Bảng kê'!J5:J9)"; s["A4"] = "Tỷ lệ thuế"; s["B4"] = "=IF('Bảng kê'!G10=0,0,'Bảng kê'!I10/'Bảng kê'!G10)"; s["B4"].number_format = "0.0%"; s.column_dimensions["A"].width = 24; s.column_dimensions["B"].width = 20
for r in (1, 3): s.cell(r, 2).number_format = "#,##0"
wb.save(f"{OUT}/bang-ke-hoa-don.xlsx")

# 2. Stock movements as an Excel table without a total row
wb = Workbook(); ws = wb.active; ws.title = "Nhập xuất"
header(ws, 1, ["STT", "Số phiếu", "Ngày", "Loại phiếu", "Mã hàng", "Tên hàng", "ĐVT", "Số lượng", "Đơn giá", "Thành tiền"], [6, 12, 13, 12, 12, 34, 9, 11, 15, 18])
F2 = ["0", "@", "dd/mm/yyyy", None, "@", None, None, "#,##0", "#,##0", "#,##0"]
for r, v in [(2, (1, "PNK0001", dt.date(2026, 1, 3), "Nhập", "VT100", "Giấy in A4", "Ream", 20, 78000)), (3, (2, "PXK0001", dt.date(2026, 1, 6), "Xuất", "VT100", "Giấy in A4", "Ream", 5, 78000))]:
    style(ws, r, F2)
    for c, x in enumerate(v, 1): ws.cell(r, c, x)
    ws.cell(r, 10, f"=H{r}*I{r}")
t = Table(displayName="NhapXuat", ref="A1:J3"); t.tableStyleInfo = TableStyleInfo(name="TableStyleLight9", showRowStripes=True); ws.add_table(t)
ws.conditional_formatting.add("H2:H3", DataBarRule(start_type="min", end_type="max", color="5B9BD5"))
s = wb.create_sheet("Báo cáo"); s["A1"] = "Tổng nhập"; s["B1"] = "=SUMIF('Nhập xuất'!D2:D3,\"Nhập\",'Nhập xuất'!J2:J3)"; s["A2"] = "Tổng xuất"; s["B2"] = "=SUMIF('Nhập xuất'!D2:D3,\"Xuất\",'Nhập xuất'!J2:J3)"
wb.save(f"{OUT}/nhap-xuat-kho.xlsx")

# 3. Leave register that is already in use
wb = Workbook(); ws = wb.active; ws.title = "Nghỉ phép"; ws["A1"] = "THEO DÕI NGHỈ PHÉP"; ws["A1"].font = Font(bold=True, size=14)
header(ws, 3, ["STT", "Họ và tên", "Số CCCD", "Phòng ban", "Từ ngày", "Đến ngày", "Số ngày", "Lý do"], [6, 26, 16, 16, 13, 13, 10, 34])
for r, v in [(4, (1, "Nguyễn Thị Mẫu", "001199000001", "Kế toán", dt.date(2026, 1, 12), dt.date(2026, 1, 13), None, "Việc gia đình")), (5, (2, "Trần Văn Giả Định", "001188000002", "Kinh doanh", dt.date(2026, 2, 2), dt.date(2026, 2, 6), None, "Về quê"))]:
    style(ws, r, ["0", None, "@", None, "dd/mm/yyyy", "dd/mm/yyyy", "0", None])
    for c, x in enumerate(v, 1): ws.cell(r, c, x)
    ws.cell(r, 7, f"=F{r}-E{r}+1")
wb.save(f"{OUT}/theo-doi-nghi-phep.xlsx")

# 4. Department cost table
wb = Workbook(); ws = wb.active; ws.title = "Chi phí"
header(ws, 1, ["STT", "Đơn vị", "Kỳ báo cáo", "Phòng ban", "Kế hoạch", "Thực hiện", "Chênh lệch"], [6, 44, 18, 18, 18, 18, 18]); style(ws, 2, ["0", None, None, None, "#,##0", "#,##0", "#,##0;[Red]-#,##0"]); ws["G2"] = "=F2-E2"
wb.save(f"{OUT}/chi-phi-phong-ban.xlsx")
