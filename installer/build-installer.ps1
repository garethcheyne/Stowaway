#requires -Version 7.0
<#
.SYNOPSIS
  Publishes both projects in Release mode and (optionally) builds the Inno Setup installer.

.PARAMETER Version
  Version string to embed in the installer filename and manifest. Default 1.0.0.

.PARAMETER SkipInstaller
  Skip the Inno Setup compile step. Useful for a dev publish-only run.

.EXAMPLE
  ./installer/build-installer.ps1
#>
[CmdletBinding()]
param(
    [string]$Version = "1.0.0",
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

Write-Host "== Publishing Stowaway.Service ==" -ForegroundColor Cyan
dotnet publish src/Stowaway.Service/Stowaway.Service.csproj `
    -c Release -r win-x64 --self-contained false `
    -o publish/service /p:Version=$Version

Write-Host "== Publishing Stowaway.App ==" -ForegroundColor Cyan
dotnet publish src/Stowaway.App/Stowaway.App.csproj `
    -c Release -r win-x64 --self-contained false `
    -o publish/app /p:Version=$Version

if ($SkipInstaller) {
    Write-Host "Skipping installer build." -ForegroundColor Yellow
    return
}

$iscc = @(
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    Write-Warning "Inno Setup not found. Install from https://jrsoftware.org/isdl.php, or pass -SkipInstaller."
    return
}

Write-Host "== Compiling installer ==" -ForegroundColor Cyan
& $iscc "/DAppVersion=$Version" "installer/Stowaway.iss"
Write-Host "`nInstaller output:" -ForegroundColor Green
Get-ChildItem installer/dist -ErrorAction SilentlyContinue | Format-Table Name, Length, LastWriteTime
