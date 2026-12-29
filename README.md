# Intelligent Document Processing and Data Automation System

Web application that reads Vietnamese office documents (PDF, scans, photos), extracts their data, checks it, lets a person correct it, and writes it into an **existing** Excel file without breaking its formatting or formulas.

CSW 480, Software Engineering Capstone Project I.

## Chạy trên Windows

1. Cài [.NET SDK 10](https://dotnet.microsoft.com/download) (bản 8 trở lên cũng chạy được).
2. Bấm đúp `scripts\setup.bat`: cài Tesseract OCR và tải Poppler (chỉ cần làm một lần).
3. Bấm đúp `scripts\run.bat`: chương trình mở tại http://localhost:5080.

Tài liệu thử nghiệm nằm ở `samples/documents`, file Excel mẫu ở `samples/templates`. Tất cả đều là dữ liệu giả lập.

Đặt dự án ở đường dẫn không có dấu tiếng Việt, vì Tesseract và Poppler có thể không mở được đường dẫn có dấu.

## What it does

| Step | What happens |
| --- | --- |
| Upload | PDF; pictures (PNG, JPG, WEBP, BMP); Excel (.xlsx, .xlsm, .xls, .xlsb); Word (.docx); CSV. File type is checked by content; identical files are rejected. |
| Read | PDFs with a text layer are read directly. Scans are straightened, table lines are located and erased, then Tesseract reads the text. |
| Read Excel, Word, CSV | Cells are read directly, without recognition. In a workbook with many sheets the visible sheet that matches best is used. Macros are never run. |
| Classify and extract | A JSON profile per document type (`config/profiles`) lists labels, columns and rules: invoice, export invoice, stock slip, administrative form, data table. |
| Check | Missing values, wrong formats, tax code check digit, arithmetic (quantity × price, sums, VAT), duplicate rows and documents. |
| Review | Original page and data side by side; the source of each value is highlighted. Errors block approval. |
| Write to a register | Link an Excel file on this computer once. Each approved document then becomes a new row in that same file with one click. A copy of the file is kept before every write, and writing stops if the file is open in Excel, its headings changed or the document is already in it. Registers may be .xlsx or .xlsm; macros are kept. |
| Export a copy | Fills prepared blank rows, inserts more above the total row if needed, and moves every formula, chart, format and named range with them. The uploaded workbook is never overwritten. |

## Structure

```
config/profiles   one JSON file per document type
src/Idp.Core      extraction, validation, Excel engine (no external packages)
src/Idp.Imaging   PNG/JPEG decoding (SkiaSharp)
src/Idp.Api       ASP.NET Core API, SQLite via EF Core, built interface in wwwroot
frontend          React + TypeScript source
tests/Idp.Tests   unit tests          tests/Idp.Bench  accuracy measurement
tests/e2e         browser test        tests/eval-data  synthetic documents with ground truth
```

## Development

```
dotnet test tests/Idp.Tests
dotnet run --project tests/Idp.Bench          # needs Tesseract and Poppler
cd frontend
npm install
npm run dev                                   # with the API running on port 5080
npm run build                                 # writes to src/Idp.Api/wwwroot
```

## Private settings

Files in `config/profiles.local` have the same format as `config/profiles`, replace a public profile with the same `id`, and are ignored by git. Use them for layouts, sheet names and column mappings that belong to one customer. Never commit customer files: `*.xlsm` and `samples/private/` are ignored as well.

## Optional AI step

Off by default. When on, it sends the recognised **text** of a document to the configured service and only fills fields that OCR left empty. Every such value must occur in the document and is marked for review.

Create `src/Idp.Api/appsettings.Local.json`:

```json
{ "Idp": { "Ai": { "Enabled": true, "BaseUrl": "https://your-service/v1", "Model": "model-name" } } }
```

and put the key in the `IDP_AI_KEY` environment variable. Any service with an OpenAI-compatible `chat/completions` endpoint works.

## Limits of this version

- No sign-in: the server listens on `localhost` only. Do not expose it to a network.
- Accuracy was measured on synthetic documents in a small number of layouts. Real documents will be harder.
- Handwriting is not supported.
- Registers must be `.xlsx` or `.xlsm`; `.xls` and `.xlsb` can only be read.
- When a register has formulas that read another workbook, only formulas affected by the new rows are calculated, so stored values of the others are kept. New formulas that need the other workbook are reported and get their value in Excel.
