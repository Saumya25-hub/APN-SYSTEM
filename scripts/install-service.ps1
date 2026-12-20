<#
.SYNOPSIS
    Installs and configures the APNSYSTEM Session 0 Windows Service with SCM crash recovery.
.NOTES
    Requires Administrator elevation AND explicit user confirmation.
#>
param(
    [string]$BinaryPath = (Join-Path $PSScriptRoot "..\APNSYSTEM.Service\bin\Debug\net10.0-windows\APNSYSTEM.Service.exe"),
    [switch]$Yes
)

$ErrorActionPreference = "Stop"
$ServiceName = "APNSYSTEM.Engine"
$DisplayName = "APNSYSTEM Multiseat Engine Service"
$Description = "Session 0 service hosting SDDL-hardened Named Pipe IPC (SY + BA only) and consent-gated engine orchestration for APNSYSTEM."

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Error "Administrator privileges are required to install '$ServiceName'. Re-run PowerShell as Administrator."
    exit 1
}

$resolved = (Resolve-Path $BinaryPath).Path
if (-not (Test-Path $resolved)) {
    Write-Error "Service binary not found: $resolved"
    exit 1
}

Write-Host "Planned action:" -ForegroundColor Cyan
Write-Host "  Service Name : $ServiceName"
Write-Host "  Binary Path  : $resolved"
Write-Host "  Pipe DACL    : D:P(A;;GA;;;SY)(A;;GA;;;BA) (LocalSystem + Administrators ONLY)"
Write-Host "  SCM Recovery : Restart after 5s, 15s, 60s (reset 24h)"
Write-Host ""

if (-not $Yes) {
    $confirm = Read-Host "Type YES to register and start this service"
    if ($confirm -ne "YES") {
        Write-Host "Cancelled by user." -ForegroundColor Yellow
        exit 0
    }
}

$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
    Write-Host "Stopping existing service '$ServiceName'..."
    Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
    sc.exe delete $ServiceName | Out-Null
    Start-Sleep -Seconds 2
}

sc.exe create $ServiceName binPath= "`"$resolved`"" start= demand DisplayName= "`"$DisplayName`"" obj= "LocalSystem"
if ($LASTEXITCODE -ne 0) { throw "sc.exe create failed with exit code $LASTEXITCODE" }

sc.exe description $ServiceName "$Description" | Out-Null
sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "sc.exe failure config failed with exit code $LASTEXITCODE" }

Start-Service -Name $ServiceName
Get-Service -Name $ServiceName | Format-List Name, Status, StartType, DisplayName
Write-Host "Service '$ServiceName' installed and started cleanly." -ForegroundColor Green
