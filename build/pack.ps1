# Builds the installer: releases/Kirinuki-win-Setup.exe
# Run from anywhere: powershell -ExecutionPolicy Bypass -File build/pack.ps1 [-Version 0.1.0]
param([string]$Version)
$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
Set-Location $root

if (-not $Version) {
    $Version = ([xml](Get-Content "src\Kirinuki\Kirinuki.csproj")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
Write-Host "Packing Kirinuki $Version"

dotnet tool restore | Out-Null
dotnet test tests\Kirinuki.Core.Tests -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw "tests failed" }

# The guide ships with the app, so it is written fresh from its source every time.
& (Join-Path $PSScriptRoot "make-guide.ps1")

# Self-contained: the installed app needs no .NET runtime on the machine.
Remove-Item -Recurse -Force publish -ErrorAction SilentlyContinue
dotnet publish src\Kirinuki -c Release -r win-x64 --self-contained -p:Version=$Version -o publish --nologo
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

dotnet vpk pack --packId Kirinuki --packVersion $Version --packDir publish --mainExe Kirinuki.exe `
    --packTitle Kirinuki --packAuthors Kirinuki --icon src\Kirinuki\Assets\kirinuki.ico --outputDir releases
if ($LASTEXITCODE -ne 0) { throw "vpk pack failed" }

Get-ChildItem releases | Format-Table Name, @{ n = "MB"; e = { [math]::Round($_.Length / 1MB, 1) } }
