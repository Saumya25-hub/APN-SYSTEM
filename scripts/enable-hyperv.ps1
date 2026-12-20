<#
.SYNOPSIS
    Checks compatibility and enables Windows Hyper-V (Microsoft-Hyper-V-All)
    to unlock true isolated HyperVVmSeats on Windows 10/11 Pro, Education, or Enterprise.
.NOTES
    Requires Administrator elevation AND explicit user confirmation.
    A reboot is required after enabling Hyper-V.
#>
param([switch]$Yes)

$ErrorActionPreference = "Stop"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Error "Please re-run PowerShell as Administrator to enable Hyper-V."
    exit 1
}

$winver = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
if ($winver.EditionID -match 'Core') {
    Write-Error "Windows Home ($($winver.EditionID)) does not support Hyper-V. Upgrade to Windows Pro/Edu/Ent."
    exit 1
}

$cs = Get-CimInstance Win32_ComputerSystem
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
Write-Host "OS Edition      : $($winver.EditionID) (Build $($winver.CurrentBuild))" -ForegroundColor Cyan
Write-Host "Total RAM       : $([math]::Round($cs.TotalPhysicalMemory / 1GB, 2)) GB" -ForegroundColor Cyan
Write-Host "Hypervisor      : $($cs.HypervisorPresent)" -ForegroundColor Cyan
Write-Host "Firmware VT-x   : $($cpu.VirtualizationFirmwareEnabled)" -ForegroundColor Cyan

if (-not $cs.HypervisorPresent -and -not $cpu.VirtualizationFirmwareEnabled) {
    Write-Warning "CPU virtualization (VT-x / AMD-V / SVM) appears disabled in BIOS. Enable it first."
}

$feature = Get-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V-All
if ($feature.State -eq "Enabled") {
    Write-Host "Hyper-V (Microsoft-Hyper-V-All) is already ENABLED." -ForegroundColor Green
    exit 0
}

Write-Host ""
if (-not $Yes) {
    $ans = Read-Host "Type YES to enable Microsoft-Hyper-V-All (reboot required afterward)"
    if ($ans -ne "YES") {
        Write-Host "Cancelled by user." -ForegroundColor Yellow
        exit 0
    }
}

Enable-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V-All -All -NoRestart
Write-Host "Hyper-V enabled! Reboot your PC once to activate vmms and HyperVVmSeats." -ForegroundColor Green
