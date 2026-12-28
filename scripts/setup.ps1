# Prepares this computer: checks the .NET SDK, installs Tesseract OCR, downloads Poppler into tools\poppler.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

Write-Host '1/3  .NET SDK' -ForegroundColor Cyan
$sdks = @()
if (Get-Command dotnet -ErrorAction SilentlyContinue) { $sdks = @(dotnet --list-sdks) }
$major = ($sdks | ForEach-Object { [int]($_ -split '\.')[0] } | Measure-Object -Maximum).Maximum
if (-not $major -or $major -lt 8) {
  Write-Host '     Not found. Install the .NET 10 SDK from https://dotnet.microsoft.com/download, then run this script again.' -ForegroundColor Yellow
  exit 1
}
Write-Host "     OK (version $major)"

Write-Host '2/3  Tesseract OCR' -ForegroundColor Cyan
$candidates = @("$env:ProgramFiles\Tesseract-OCR\tesseract.exe", "$env:LOCALAPPDATA\Programs\Tesseract-OCR\tesseract.exe")
function Find-Tesseract { $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1 }
if ((Find-Tesseract) -or (Get-Command tesseract -ErrorAction SilentlyContinue)) { Write-Host '     OK' }
else {
  if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
    Write-Host '     winget is missing. Install Tesseract from https://github.com/UB-Mannheim/tesseract/wiki, then run this script again.' -ForegroundColor Yellow
    exit 1
  }
  winget install --id UB-Mannheim.TesseractOCR --exact --accept-package-agreements --accept-source-agreements
  if (-not (Find-Tesseract)) {
    Write-Host '     Installation did not finish. Install it from https://github.com/UB-Mannheim/tesseract/wiki' -ForegroundColor Yellow
    exit 1
  }
}

Write-Host '3/3  Poppler (reads PDF files)' -ForegroundColor Cyan
$target = Join-Path $root 'tools\poppler'
if (Get-ChildItem $target -Recurse -Filter pdftoppm.exe -ErrorAction SilentlyContinue) { Write-Host '     OK' }
else {
  $version = '24.08.0-0'
  $zip = Join-Path $env:TEMP "poppler-$version.zip"
  Invoke-WebRequest "https://github.com/oschwartz10612/poppler-windows/releases/download/v$version/Release-$version.zip" -OutFile $zip -UseBasicParsing
  Expand-Archive $zip -DestinationPath $target -Force
  Remove-Item $zip
  if (-not (Get-ChildItem $target -Recurse -Filter pdftoppm.exe)) { throw 'Poppler archive did not contain pdftoppm.exe' }
  Write-Host '     OK'
}
Write-Host "`nReady. Start the application with scripts\run.bat" -ForegroundColor Green
