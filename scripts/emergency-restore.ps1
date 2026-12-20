<#
.SYNOPSIS
    Emergency standalone recovery script for APNSYSTEM.
    Works even if the UI or background service is crashed or unresponsive.
    Stops APNSYSTEM.Engine, activates Safe Bypass Mode, and revokes engine consent.
#>
$ErrorActionPreference = "Continue"
$ServiceName = "APNSYSTEM.Engine"
$DataDir = Join-Path $env:ProgramData "APNSYSTEM"

Write-Host "=== APNSYSTEM EMERGENCY RESTORE ===" -ForegroundColor Yellow

# 1. Stop service if installed & running
$svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($svc -and $svc.Status -ne "Stopped") {
    Write-Host "Stopping service '$ServiceName'..."
    Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
}

# 2. Ensure data directory exists
if (-not (Test-Path $DataDir)) {
    New-Item -ItemType Directory -Path $DataDir -Force | Out-Null
}

# 3. Activate Safe Bypass Mode so next boot stays in normal single-user Windows
$bootStatePath = Join-Path $DataDir "engine-boot-state.json"
@{
    SafeBypassMode = $true
    ConsecutiveUncleanBoots = 0
    IsCurrentlyRunning = $false
    LastEmergencyRestoreAt = (Get-Date).ToString("o")
} | ConvertTo-Json | Set-Content -Path $bootStatePath -Encoding UTF8

# 4. Revoke active consent file
$consentPath = Join-Path $DataDir "consent.json"
if (Test-Path $consentPath) {
    try {
        $c = Get-Content -Raw $consentPath | ConvertFrom-Json
        $c.Granted = $false
        $c.ApprovedScopes = @()
        $c.Timestamp = (Get-Date).ToString("o")
        $c | ConvertTo-Json | Set-Content -Path $consentPath -Encoding UTF8
    } catch {
        Remove-Item $consentPath -Force -ErrorAction SilentlyContinue
    }
}

# 5. Append audit entry
$auditPath = Join-Path $DataDir "engine-audit.log"
"$((Get-Date).ToString('o')) | SECURITY | EMERGENCY_RESTORE_SCRIPT | caller=$env:USERDOMAIN\$env:USERNAME | SafeBypass enabled and consent revoked." | Add-Content -Path $auditPath -Encoding UTF8

Write-Host "Done! PC is in Safe Bypass Mode (normal single-user Windows)." -ForegroundColor Green
Write-Host "Boot state : $bootStatePath"
Write-Host "Audit log  : $auditPath"
