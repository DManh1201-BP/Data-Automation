# Reports which tools are installed. Changes nothing on this computer.
$root = Split-Path -Parent $PSScriptRoot
$log = Join-Path $root 'logs\env.txt'
New-Item -ItemType Directory -Force -Path (Split-Path $log) | Out-Null
function Probe($name, $exe, $arguments) {
  $cmd = Get-Command $exe -ErrorAction SilentlyContinue | Select-Object -First 1
  if ($null -eq $cmd) { return "$name : NOT FOUND" }
  try { $out = (& $cmd.Source @arguments 2>&1 | Out-String).Trim() } catch { $out = "ERROR $_" }
  return "$name : $($cmd.Source)`r`n$out"
}
$lines = @()
$lines += "Windows : $([Environment]::OSVersion.Version)  PowerShell $($PSVersionTable.PSVersion)"
$lines += Probe 'dotnet sdks' 'dotnet' @('--list-sdks')
$lines += Probe 'dotnet runtimes' 'dotnet' @('--list-runtimes')
$lines += Probe 'node' 'node' @('--version')
$lines += Probe 'npm' 'npm.cmd' @('--version')
$lines += Probe 'winget' 'winget' @('--version')
$lines += Probe 'tesseract (PATH)' 'tesseract' @('--version')
$lines += Probe 'pdftoppm (PATH)' 'pdftoppm' @('-v')
foreach ($p in @("$env:ProgramFiles\Tesseract-OCR\tesseract.exe", "$env:LOCALAPPDATA\Programs\Tesseract-OCR\tesseract.exe")) {
  $lines += "$p : $(Test-Path $p)"
}
$lines | Out-File -FilePath $log -Encoding utf8
$lines
Write-Host "`r`nSaved to $log" -ForegroundColor Green
