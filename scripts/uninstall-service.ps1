<#
.SYNOPSIS
    Stops and cleanly removes the APNSYSTEM Session 0 Windows Service.
#>
$ErrorActionPreference = "Stop"
$ServiceName = "APNSYSTEM.Engine"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Error "Administrator privileges are required to remove '$ServiceName'. Re-run PowerShell as Administrator."
    exit 1
}

$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if (-not $existing) {
    Write-Host "Service '$ServiceName' is not installed." -ForegroundColor Yellow
    exit 0
}

Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
sc.exe delete $ServiceName
if ($LASTEXITCODE -ne 0) { throw "sc.exe delete failed with exit code $LASTEXITCODE" }

Write-Host "Service '$ServiceName' stopped and removed." -ForegroundColor Green
