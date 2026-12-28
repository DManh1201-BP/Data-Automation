# Builds and starts the application, then opens it in the default browser.
$root = Split-Path -Parent $PSScriptRoot
$major = (dotnet --list-sdks | ForEach-Object { [int]($_ -split '\.')[0] } | Measure-Object -Maximum).Maximum
$tfm = "net$([Math]::Min($major, 10)).0"
Write-Host "Building ($tfm)..."
dotnet build "$root\src\Idp.Api" -c Release -p:AppTfm=$tfm --nologo -v quiet
if ($LASTEXITCODE -ne 0) { Write-Host 'Build failed.' -ForegroundColor Red; exit 1 }
Start-Job { for ($i = 0; $i -lt 60; $i++) { try { Invoke-WebRequest http://localhost:5080/api/system -UseBasicParsing | Out-Null; Start-Process http://localhost:5080; break } catch { Start-Sleep -Milliseconds 500 } } } | Out-Null
Write-Host 'Running at http://localhost:5080. Close this window to stop.' -ForegroundColor Green
dotnet run --project "$root\src\Idp.Api" -c Release -p:AppTfm=$tfm --no-build
