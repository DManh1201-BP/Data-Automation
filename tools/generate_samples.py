"""Generates the synthetic Vietnamese evaluation set (documents + ground truth).

All names, tax codes and numbers are random and fictional.
Usage: python tools/generate_samples.py OUT_DIR [docs_per_type] [seed]
Needs: playwright (Chrome), pdftoppm, opencv-python, numpy
"""
import json, os, random, subprocess, sys
import cv2, numpy as np
from playwright.sync_api import sync_playwright

OUT = sys.argv[1]; N = int(sys.argv[2]) if len(sys.argv) > 2 else 10; SEED = int(sys.argv[3]) if len(sys.argv) > 3 else 480
R = random.Random(SEED); NP = np.random.default_rng(SEED)
os.makedirs(OUT, exist_ok=True)

HO = "Nguyễn Trần Lê Phạm Hoàng Huỳnh Phan Vũ Võ Đặng Bùi Đỗ Hồ Ngô".split()
DEM = ["Văn", "Thị", "Minh", "Thanh", "Quốc", "Ngọc", "Đức", "Thu", "Hữu", "Khánh"]
TEN = "An Bình Châu Dũng Giang Hà Hải Hạnh Hương Khoa Lan Linh Long Mai Nam Nga Phúc Quân Sơn Thảo Trang Tuấn Vy Yến".split()
CO = ["Công ty TNHH Thương mại Sao Mẫu", "Công ty Cổ phần Bình Minh Giả Định", "Công ty TNHH Dịch vụ Hoa Sen Mẫu", "Công ty Cổ phần Vật tư Đông Hải Mẫu",
      "Công ty TNHH Thiết bị Văn phòng Ánh Dương Mẫu", "Công ty Cổ phần Thực phẩm Cánh Đồng Mẫu", "Công ty TNHH Xây dựng Trường Phát Mẫu"]
ST = ["Lê Lợi", "Nguyễn Trãi", "Hai Bà Trưng", "Trần Hưng Đạo", "Quang Trung", "Lý Thường Kiệt"]
CITY = ["TP. Hồ Chí Minh", "Hà Nội", "Đà Nẵng", "Cần Thơ", "Bình Dương"]
ITEMS = [("Giấy in A4 Double A 70gsm", "Ream", 78000), ("Bút bi Thiên Long TL-027", "Cây", 4500), ("Mực in laser HP 12A", "Hộp", 1250000), ("Bìa hồ sơ nhựa", "Cái", 6500),
         ("Bàn làm việc gỗ ép 1m2", "Cái", 1850000), ("Ghế xoay văn phòng", "Cái", 1290000), ("Chuột không dây", "Cái", 245000), ("Bàn phím cơ", "Cái", 890000), ("Màn hình LCD 24 inch", "Cái", 3150000),
         ("Cáp mạng Cat6", "Mét", 8200), ("Nước khoáng 500ml", "Thùng", 96000), ("Cà phê rang xay", "Kg", 215000), ("Băng keo trong", "Cuộn", 12000), ("Sổ tay bìa cứng", "Quyển", 38000)]
PB = ["Kế toán", "Kinh doanh", "Nhân sự", "Kỹ thuật", "Hành chính", "Marketing"]

def person(): return f"{R.choice(HO)} {R.choice(DEM)} {R.choice(TEN)}"
def tax():
    while True:
        d = [int(c) for c in "03"] + [R.randint(0, 9) for _ in range(7)]
        k = 10 - sum(a * b for a, b in zip(d, [31, 29, 23, 19, 17, 13, 7, 5, 3])) % 11
        if k != 10: return "".join(map(str, d)) + str(k)
def addr(): return f"{R.randint(1,299)} {R.choice(ST)}, {R.choice(CITY)}"
def m(n): return f"{n:,}".replace(",", ".")
def day(): return R.randint(1, 28), R.randint(1, 12), R.choice([2025, 2026])
def iso(d): return f"{d[2]}-{d[1]:02d}-{d[0]:02d}"
def dmy(d): return f"{d[0]:02d}/{d[1]:02d}/{d[2]}"
def ndate(d): return f"Ngày {d[0]:02d} tháng {d[1]:02d} năm {d[2]}"

def lines(k):
    out = []
    for i, (n, u, p) in enumerate(R.sample(ITEMS, k)):
        q = R.randint(1, 40); out.append(dict(stt=i + 1, itemName=n, unit=u, quantity=q, unitPrice=p, amount=q * p))
    return out
def table(heads, rows, aligns, light=False):
    h = "".join(f"<th>{x}</th>" for x in heads)
    b = "".join("<tr>" + "".join(f"<td style='text-align:{a}'>{c}</td>" for c, a in zip(r, aligns)) + "</tr>" for r in rows)
    return f"<table class='{'light' if light else 'grid'}'><tr>{h}</tr>{b}</table>"

CSS = """@page{size:A4;margin:16mm 15mm}body{font-family:'Liberation Serif';font-size:13.5pt;line-height:1.5}
h1{text-align:center;font-size:19pt;margin:6px 0}.c{text-align:center}.r{text-align:right}table{border-collapse:collapse;width:100%;margin:12px 0}
th,td{padding:5px 7px}.grid th,.grid td{border:1px solid #000}.light th{border-bottom:2px solid #000}.light td{border-bottom:1px solid #bbb}
.s{display:flex;justify-content:space-between;margin-top:30px;text-align:center}.sans{font-family:'Liberation Sans';font-size:12pt}"""

def invoice(v):
    d = day(); L = lines(R.randint(2, 6)); sub = sum(x["amount"] for x in L); rate = R.choice([8, 10]); vat = round(sub * rate / 100)
    a, b = R.sample(CO, 2); ta, tb = tax(), tax(); ser = f"1C{str(d[2])[2:]}T{R.choice('ABCDEH')}{R.choice('ABCDEH')}"; no = f"{R.randint(1,99999):08d}"
    rows = [[x["stt"], x["itemName"], x["unit"], x["quantity"], m(x["unitPrice"]), m(x["amount"])] for x in L]; al = ["center", "left", "center", "right", "right", "right"]
    if v == 0:
        body = f"""<h1>HÓA ĐƠN GIÁ TRỊ GIA TĂNG</h1><p class=c>{ndate(d)}</p><p class=r>Ký hiệu: {ser}<br>Số: {no}</p>
<p>Đơn vị bán hàng: {a}<br>Mã số thuế: {ta}<br>Địa chỉ: {addr()}</p><p>Họ tên người mua hàng: {person()}<br>Tên đơn vị: {b}<br>Mã số thuế: {tb}<br>Địa chỉ: {addr()}<br>Hình thức thanh toán: Chuyển khoản</p>
{table(["STT","Tên hàng hóa, dịch vụ","Đơn vị tính","Số lượng","Đơn giá","Thành tiền"], rows, al)}
<p class=r>Cộng tiền hàng: {m(sub)}<br>Thuế suất GTGT: {rate}%<br>Tiền thuế GTGT: {m(vat)}<br><b>Tổng cộng tiền thanh toán: {m(sub+vat)}</b></p>
<div class=s><div>Người mua hàng<br><i>(Ký, ghi rõ họ tên)</i></div><div>Người bán hàng<br><i>(Ký, ghi rõ họ tên)</i></div></div>"""
    else:
        body = f"""<div class=sans><h1>HÓA ĐƠN BÁN HÀNG</h1><p>Số hóa đơn: {no}<br>Ký hiệu: {ser}<br>Ngày lập: {dmy(d)}</p>
<p>Tên người bán: {a}<br>MST: {ta}</p><p>Tên người mua: {b}<br>MST: {tb}</p>
{table(["STT","Tên sản phẩm","ĐVT","SL","Đơn giá","Thành tiền"], rows, al, True)}
<p class=r>Tổng tiền chưa thuế: {m(sub)} đ<br>Thuế suất: {rate}%<br>Tiền thuế: {m(vat)} đ<br><b>Tổng thanh toán: {m(sub+vat)} đ</b></p></div>"""
    f = dict(invoiceNumber=no, invoiceSeries=ser, issueDate=iso(d), sellerName=a, sellerTaxCode=ta, buyerName=b, buyerTaxCode=tb, subtotal=sub, vatRate=rate, vatAmount=vat, totalAmount=sub + vat)
    return body, f, L

def slip(v):
    d = day(); L = lines(R.randint(3, 7)); inn = R.random() < .5; p = person(); kho = R.choice(["Kho Tổng", "Kho Bình Tân", "Kho Vật Tư 2", "Kho Thủ Đức"])
    no = f"{'PNK' if inn else 'PXK'}{R.randint(1,999):04d}"; tot = sum(x["amount"] for x in L); t = "NHẬP" if inn else "XUẤT"; c = R.choice(CO); ly = "Nhập hàng theo hợp đồng" if inn else "Xuất hàng cho phòng ban"
    for x in L: x["itemCode"] = f"VT{R.randint(100,999)}"
    rows = [[x["stt"], x["itemName"], x["itemCode"], x["unit"], x["quantity"], m(x["unitPrice"]), m(x["amount"])] for x in L]; al = ["center", "left", "center", "center", "right", "right", "right"]
    if v == 0:
        body = f"""<p>Đơn vị: {c}</p><h1>PHIẾU {t} KHO</h1><p class=c>{ndate(d)}<br>Số: {no}</p><p>Họ và tên người {'giao' if inn else 'nhận'}: {p}<br>Lý do: {ly}<br>{'Nhập tại' if inn else 'Xuất tại'} kho: {kho}</p>
{table(["STT","Tên hàng hóa","Mã số","Đơn vị tính","Số lượng","Đơn giá","Thành tiền"], rows, al)}<p class=r><b>Tổng cộng: {m(tot)}</b></p>
<div class=s><div>Người lập phiếu</div><div>Thủ kho</div><div>Kế toán trưởng</div></div>"""
    else:
        body = f"""<div class=sans><h1>PHIẾU {t} KHO</h1><p>Số phiếu: {no}<br>Ngày: {dmy(d)}<br>Đơn vị: {c}<br>Người {'giao' if inn else 'nhận'}: {p}<br>Lý do: {ly}<br>Kho: {kho}</p>
{table(["STT","Tên vật tư","Mã hàng","ĐVT","SL","Đơn giá","Thành tiền"], rows, al, True)}<p class=r><b>Tổng tiền: {m(tot)}</b></p></div>"""
    return body, dict(slipNumber=no, slipDate=iso(d), slipType="Nhập" if inn else "Xuất", organization=c, partner=p, warehouse=kho, reason=ly, totalAmount=tot), L

def form(v):
    p = person(); bd = (R.randint(1, 28), R.randint(1, 12), R.randint(1980, 2003)); idn = "0" + "".join(str(R.randint(0, 9)) for _ in range(11)); ph = "09" + "".join(str(R.randint(0, 9)) for _ in range(8))
    pb = R.choice(PB); a = addr(); d1 = day(); d2 = (min(28, d1[0] + R.randint(0, 5)), d1[1], d1[2]); ly = R.choice(["Giải quyết việc gia đình", "Khám sức khỏe định kỳ", "Tham dự lễ cưới người thân", "Về quê thăm gia đình"]); cv = R.choice(["Nhân viên", "Trưởng nhóm", "Chuyên viên"])
    head = "<p class=c><b>CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM</b><br>Độc lập - Tự do - Hạnh phúc</p><h1>ĐƠN XIN NGHỈ PHÉP</h1>"
    if v == 0:
        body = head + f"""<p>Kính gửi: Ban Giám đốc và Phòng Nhân sự</p><p>Họ và tên: {p}<br>Ngày sinh: {dmy(bd)}<br>Số CCCD: {idn}<br>Số điện thoại: {ph}<br>Địa chỉ: {a}<br>Chức vụ: {cv}<br>Phòng ban: {pb}</p>
<p>Từ ngày: {dmy(d1)}<br>Đến ngày: {dmy(d2)}<br>Lý do: {ly}</p><p>Tôi xin cam đoan nội dung trên là đúng sự thật.</p><div class=s><div>Trưởng bộ phận</div><div>Người làm đơn</div></div>"""
    else:
        body = f"<div class=sans>{head}<p>Tôi tên là: {p}<br>Sinh ngày: {dmy(bd)}<br>CMND/CCCD: {idn}<br>Điện thoại: {ph}<br>Nơi ở hiện nay: {a}<br>Chức danh: {cv}<br>Bộ phận: {pb}<br>Nghỉ từ ngày: {dmy(d1)}<br>Đến hết ngày: {dmy(d2)}<br>Lý do nghỉ: {ly}</p></div>"
    return body, dict(fullName=p, birthDate=iso(bd), idNumber=idn, phone=ph, address=a, position=cv, department=pb, fromDate=iso(d1), toDate=iso(d2), reason=ly), []

def report(v):
    mth, y = R.randint(1, 12), R.choice([2025, 2026]); L = []
    for i, x in enumerate(R.sample(PB, R.randint(4, 6))):
        pl = R.randint(50, 900) * 1000000; ac = R.randint(40, 950) * 1000000; L.append(dict(stt=i + 1, department=x, planned=pl, actual=ac, difference=ac - pl))
    neg = lambda n: ("-" if n < 0 else "") + m(abs(n)); rows = [[x["stt"], x["department"], m(x["planned"]), m(x["actual"]), neg(x["difference"])] for x in L]; tp, ta = sum(x["planned"] for x in L), sum(x["actual"] for x in L); al = ["center", "left", "right", "right", "right"]; c = R.choice(CO); p = person()
    rows.append(["", "Tổng cộng", m(tp), m(ta), neg(ta - tp)])
    H = ["STT", "Phòng ban", "Kế hoạch", "Thực hiện", "Chênh lệch"] if v == 0 else ["STT", "Bộ phận", "Kế hoạch", "Thực tế", "Chênh lệch"]
    body = f"""<div class={'x' if v==0 else 'sans'}><p>Đơn vị: {c}</p><h1>BÁO CÁO CHI PHÍ THEO PHÒNG BAN</h1><p class=c>Kỳ báo cáo: Tháng {mth:02d}/{y}</p>{table(H, rows, al, v==1)}<p>Người lập: {p}</p></div>"""
    return body, dict(organization=c, period=f"Tháng {mth:02d}/{y}", preparedBy=p, totalPlanned=tp, totalActual=ta), L

def scan(img, hard):
    h, w = img.shape; ang = R.uniform(-1.6, 1.6) if hard else R.uniform(-.4, .4)
    img = cv2.warpAffine(img, cv2.getRotationMatrix2D((w / 2, h / 2), ang, 1), (w, h), flags=cv2.INTER_CUBIC, borderValue=255)
    f = cv2.GaussianBlur(img, (0, 0), .9 if hard else .5).astype(np.float32)
    if hard:
        f *= np.linspace(.80, 1, w, dtype=np.float32)[None, :]; f = f * .82 + 30
    f += NP.normal(0, 11 if hard else 4, img.shape).astype(np.float32)
    return np.clip(f, 0, 255).astype(np.uint8)

truth = {}
with sync_playwright() as p:
    b = p.chromium.launch(executable_path="/usr/bin/google-chrome", args=["--no-sandbox"]); pg = b.new_page()
    for typ, fn in dict(invoice=invoice, warehouse_slip=slip, admin_form=form, data_table=report).items():
        for i in range(N):
            body, f, L = fn(i % 2); base = f"{typ}_{i+1:02d}"
            pg.set_content(f"<meta charset=utf-8><style>{CSS}</style>{body}"); pdf = f"{OUT}/{base}_digital.pdf"; pg.pdf(path=pdf, format="A4", prefer_css_page_size=True)
            subprocess.run(["pdftoppm", "-r", "200", "-gray", "-png", "-singlefile", pdf, f"{OUT}/{base}_tmp"], check=True)
            im = cv2.imread(f"{OUT}/{base}_tmp.png", 0); os.remove(f"{OUT}/{base}_tmp.png")
            cv2.imwrite(f"{OUT}/{base}_scan.jpg", scan(im, False), [cv2.IMWRITE_JPEG_QUALITY, 80]); cv2.imwrite(f"{OUT}/{base}_poor.jpg", scan(im, True), [cv2.IMWRITE_JPEG_QUALITY, 55])
            truth[base] = dict(type=typ, layout=i % 2, fields=f, rows=L)
json.dump(truth, open(f"{OUT}/ground-truth.json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print(len(truth), "documents x 3 conditions")
