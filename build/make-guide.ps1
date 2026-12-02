#requires -version 5
# Builds the user guide PDF that ships with the app.
# Run from anywhere: powershell -ExecutionPolicy Bypass -File build/make-guide.ps1
$ErrorActionPreference = "Stop"
Set-Location (Join-Path $PSScriptRoot "..")

$source = Resolve-Path "docs\guide\kirinuki-guide.html"
$target = Join-Path (Get-Location) "src\Kirinuki\Assets\Kirinuki-guide.pdf"

# Edge ships with Windows; Chrome does the same job if Edge is missing.
$browsers = @(
    "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
    "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe",
    "$env:ProgramFiles\Google\Chrome\Application\chrome.exe"
)
$browser = $browsers | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $browser) { throw "Edge or Chrome is needed to write the PDF." }

# A profile of its own, so printing never touches the signed-in browser.
$profileDir = Join-Path $env:TEMP ("kirinuki-guide-" + [Guid]::NewGuid().ToString("N"))
if (Test-Path $target) { Remove-Item $target }

Write-Host "Printing $source with $(Split-Path $browser -Leaf)"
& $browser --headless=new --disable-gpu --no-first-run --no-pdf-header-footer `
    --user-data-dir="$profileDir" "--print-to-pdf=$target" "file:///$($source -replace '\\','/')" | Out-Null

for ($i = 0; $i -lt 40 -and -not (Test-Path $target); $i++) { Start-Sleep -Milliseconds 250 }
try { Remove-Item $profileDir -Recurse -Force -ErrorAction SilentlyContinue } catch {}

if (-not (Test-Path $target)) { throw "The PDF was not written." }
$size = [Math]::Round((Get-Item $target).Length / 1KB)
Write-Host "Wrote $target ($size KB)"
