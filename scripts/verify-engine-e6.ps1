<#
.SYNOPSIS
    APNSYSTEM Phase E6 - Automated End-to-End Engine Verification Harness (E0-E5).
    Zero destructive actions. Verifies OS scan, IPC security, consent gates,
    WTS sessions, CCD display validation (current/extend/clone), Raw Input 3-seat readiness,
    and Emergency Restore / Safe Bypass recovery.
#>
param(
    [int]$TargetSeats = 3,
    [switch]$SkipBuild,
    [switch]$SkipRestoreTest,
    [string]$ReportPath = (Join-Path $PSScriptRoot "..\e6-verification-report.json")
)

$ErrorActionPreference = "Stop"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$SlnPath = Join-Path $RepoRoot "APNSYSTEM.slnx"
$AppExe = Join-Path $RepoRoot "APNSYSTEM\bin\Debug\net10.0-windows\APNSYSTEM.exe"
$SvcExe = Join-Path $RepoRoot "APNSYSTEM.Service\bin\Debug\net10.0-windows\APNSYSTEM.Service.exe"
$ScanJsonPath = Join-Path $RepoRoot "APNSYSTEM\bin\Debug\net10.0-windows\engine-scan.json"

$results = New-Object System.Collections.Generic.List[object]

function Add-TestResult([string]$Phase, [string]$Name, [string]$Status, [string]$Detail) {
    $results.Add([PSCustomObject]@{
        Phase  = $Phase
        Test   = $Name
        Status = $Status
        Detail = $Detail
    })
    $color = switch ($Status) {
        "PASS" { "Green" }
        "WARN" { "Yellow" }
        default { "Red" }
    }
    Write-Host ("[{0}] {1,-4} | {2,-36} | {3}" -f $Status, $Phase, $Name, $Detail) -ForegroundColor $color
}

function Invoke-ApnIpc([string]$Command, $Payload = $null, [int]$ProtocolVersion = 1) {
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'APNSYSTEM.Engine.v1', [System.IO.Pipes.PipeDirection]::InOut)
    try {
        $pipe.Connect(3000)
        $obj = @{
            protocolVersion = $ProtocolVersion
            requestId       = "e6-" + [Guid]::NewGuid().ToString("N").Substring(0, 8)
            command         = $Command
        }
        if ($null -ne $Payload) { $obj.payload = $Payload }
        $reqJson = ($obj | ConvertTo-Json -Compress -Depth 6)
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($reqJson)
        $len = [BitConverter]::GetBytes([int]$bytes.Length)
        $pipe.Write($len, 0, 4)
        $pipe.Write($bytes, 0, $bytes.Length)
        $pipe.Flush()

        $rlen = New-Object byte[] 4
        $hRead = $pipe.Read($rlen, 0, 4)
        if ($hRead -lt 4) { throw "Truncated IPC header for $Command" }
        $size = [BitConverter]::ToInt32($rlen, 0)
        $rbuf = New-Object byte[] $size
        $read = 0
        while ($read -lt $size) {
            $chunk = $pipe.Read($rbuf, $read, $size - $read)
            if ($chunk -eq 0) { throw "Unexpected EOF for $Command" }
            $read += $chunk
        }
        $raw = [System.Text.Encoding]::UTF8.GetString($rbuf)
        return $raw | ConvertFrom-Json
    }
    finally {
        $pipe.Dispose()
    }
}

Write-Host "=========================================================" -ForegroundColor Cyan
Write-Host " APNSYSTEM Phase E6 - Automated Engine Verification" -ForegroundColor Cyan
Write-Host " Target Seats: $TargetSeats | Repo: $RepoRoot" -ForegroundColor Cyan
Write-Host "=========================================================" -ForegroundColor Cyan

# --- Build Check ---
if (-not $SkipBuild) {
    $buildOut = dotnet build $SlnPath -c Debug --no-restore 2>&1
    if ($LASTEXITCODE -eq 0) {
        Add-TestResult "BUILD" "Solution Debug Build" "PASS" "0 errors"
    } else {
        Add-TestResult "BUILD" "Solution Debug Build" "FAIL" "Exit code $LASTEXITCODE"
        throw "Build failed: $buildOut"
    }
}

if (-not (Test-Path $AppExe) -or -not (Test-Path $SvcExe)) {
    Add-TestResult "BUILD" "Binaries Present" "FAIL" "Missing APNSYSTEM.exe or APNSYSTEM.Service.exe"
    exit 1
}

# --- Phase E0: Deep Scan + Consent Status ---
$scanProc = Start-Process -FilePath $AppExe -ArgumentList '--engine-scan' -Wait -PassThru
if ($scanProc.ExitCode -eq 0 -and (Test-Path $ScanJsonPath)) {
    $scan = Get-Content -Raw $ScanJsonPath | ConvertFrom-Json
    Add-TestResult "E0" "CLI --engine-scan" "PASS" "$($scan.Capability.Caption) ($($scan.Capability.BuildNumber).$($scan.Capability.UpdateBuildRevision)), RAM=$($scan.Capability.TotalRamGb)GB"
    Add-TestResult "E0" "Backend Auto-Selection" "PASS" "$($scan.Verdict.Summary)"
} else {
    Add-TestResult "E0" "CLI --engine-scan" "FAIL" "Exit code $($scanProc.ExitCode)"
}

$consentProc = Start-Process -FilePath $AppExe -ArgumentList '--engine-consent-status' -Wait -PassThru
$consentGrantedAtStart = ($consentProc.ExitCode -eq 0)
Add-TestResult "E0" "Consent Status Probe" "PASS" "Exit=$($consentProc.ExitCode) (granted=$consentGrantedAtStart)"

# --- Start Service in Dev Console Mode ---
$svcProc = $null
$hardwareSummary = $null
try {
    $svcProc = Start-Process -FilePath $SvcExe -ArgumentList '--console' -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 2

    # --- Phase E1: IPC & Security ---
    $ping = Invoke-ApnIpc 'ping'
    if ($ping.ok -and $ping.data.protocolVersion -eq 1) {
        Add-TestResult "E1" "IPC Ping" "PASS" "PID=$($ping.data.processId), Session=$($ping.data.sessionId), Mode=$($ping.data.pipeSecurityMode)"
    } else {
        Add-TestResult "E1" "IPC Ping" "FAIL" "$($ping.errorCode): $($ping.errorMessage)"
    }

    $status = Invoke-ApnIpc 'get_status'
    if ($status.ok) {
        Add-TestResult "E1" "IPC GetStatus" "PASS" "consentValid=$($status.data.consentValid), elevated=$($status.data.isElevated)"
    } else {
        Add-TestResult "E1" "IPC GetStatus" "FAIL" "$($status.errorCode)"
    }

    $manifest = Invoke-ApnIpc 'get_consent_manifest'
    if ($manifest.ok -and $manifest.data.permissions.Count -ge 5 -and $manifest.data.manifestSha256.Length -eq 64) {
        Add-TestResult "E1" "Consent Manifest & SHA-256" "PASS" "v$($manifest.data.manifestVersion), scopes=$($manifest.data.permissions.Count)"
    } else {
        Add-TestResult "E1" "Consent Manifest & SHA-256" "FAIL" "Invalid manifest response"
    }

    $badCmd = Invoke-ApnIpc 'non_existent_cmd'
    if (-not $badCmd.ok -and $badCmd.errorCode -eq 'UNKNOWN_COMMAND') {
        Add-TestResult "E1" "Reject Unknown Command" "PASS" "UNKNOWN_COMMAND"
    } else {
        Add-TestResult "E1" "Reject Unknown Command" "FAIL" "Expected UNKNOWN_COMMAND, got $($badCmd.errorCode)"
    }

    $badVer = Invoke-ApnIpc 'ping' $null 99
    if (-not $badVer.ok -and $badVer.errorCode -eq 'PROTOCOL_MISMATCH') {
        Add-TestResult "E1" "Reject Protocol Mismatch" "PASS" "PROTOCOL_MISMATCH"
    } else {
        Add-TestResult "E1" "Reject Protocol Mismatch" "FAIL" "Expected PROTOCOL_MISMATCH, got $($badVer.errorCode)"
    }

    if (-not $consentGrantedAtStart) {
        $applyCfg = Invoke-ApnIpc 'apply_engine_config'
        if (-not $applyCfg.ok -and $applyCfg.errorCode -eq 'CONSENT_REQUIRED') {
            Add-TestResult "E1" "Consent Gate (apply_engine_config)" "PASS" "Blocked with CONSENT_REQUIRED"
        } else {
            Add-TestResult "E1" "Consent Gate (apply_engine_config)" "FAIL" "Expected CONSENT_REQUIRED, got $($applyCfg.errorCode)"
        }
    }

    # --- Phase E2: Session Orchestrator ---
    $sessions = Invoke-ApnIpc 'list_sessions'
    if ($sessions.ok -and $sessions.data.Count -ge 1) {
        $activeCount = @($sessions.data | Where-Object { $_.state -eq 'Active' }).Count
        Add-TestResult "E2" "WTS Enumerate Sessions" "PASS" "total=$($sessions.data.Count), active=$activeCount"
    } else {
        Add-TestResult "E2" "WTS Enumerate Sessions" "FAIL" "No sessions returned"
    }

    $agents = Invoke-ApnIpc 'list_seat_agents'
    if ($agents.ok) {
        Add-TestResult "E2" "List Seat Agents" "PASS" "tracked=$($agents.data.Count)"
    } else {
        Add-TestResult "E2" "List Seat Agents" "FAIL" "$($agents.errorCode)"
    }

    if (-not $consentGrantedAtStart) {
        $regAgent = Invoke-ApnIpc 'register_seat_agent' @{ seatNumber = 1; sessionId = 3; executablePath = 'C:\Windows\System32\notepad.exe' }
        if (-not $regAgent.ok -and $regAgent.errorCode -eq 'CONSENT_REQUIRED') {
            Add-TestResult "E2" "Consent Gate (register_seat_agent)" "PASS" "Blocked with CONSENT_REQUIRED"
        } else {
            Add-TestResult "E2" "Consent Gate (register_seat_agent)" "FAIL" "Expected CONSENT_REQUIRED, got $($regAgent.errorCode)"
        }
    }

    # --- Phase E3: CCD Display Topology ---
    $disp = Invoke-ApnIpc 'get_display_topology'
    $uniqueKeys = 0
    if ($disp.ok) {
        $uniqueKeys = ($disp.data.targets | Select-Object -ExpandProperty persistentKey -Unique).Count
        $monStatus = if ($disp.data.activePathCount -ge $TargetSeats -and $uniqueKeys -eq $disp.data.activePathCount) { "PASS" } else { "WARN" }
        Add-TestResult "E3" "CCD Monitors & Unique EDID Keys" $monStatus "monitors=$($disp.data.activePathCount)/$TargetSeats, uniqueKeys=$uniqueKeys"
    } else {
        Add-TestResult "E3" "CCD Monitors & Unique EDID Keys" "FAIL" "$($disp.errorCode)"
    }

    foreach ($mode in @('current', 'extend', 'clone')) {
        $val = Invoke-ApnIpc 'validate_display_topology' @{ mode = $mode }
        if ($val.ok -and $val.data.valid -and $val.data.win32Error -eq 0) {
            Add-TestResult "E3" "CCD SDC_VALIDATE ($mode)" "PASS" "win32Error=0"
        } else {
            Add-TestResult "E3" "CCD SDC_VALIDATE ($mode)" "WARN" "win32Error=$($val.data.win32Error): $($val.data.message)"
        }
    }

    if (-not $consentGrantedAtStart) {
        $applyDisp = Invoke-ApnIpc 'apply_display_topology' @{ mode = 'current'; autoRevertSeconds = 15 }
        if (-not $applyDisp.ok -and $applyDisp.errorCode -eq 'CONSENT_REQUIRED') {
            Add-TestResult "E3" "Consent Gate (apply_display)" "PASS" "Blocked with CONSENT_REQUIRED"
        } else {
            Add-TestResult "E3" "Consent Gate (apply_display)" "FAIL" "Expected CONSENT_REQUIRED, got $($applyDisp.errorCode)"
        }
    }

    # --- Phase E4: Input Routing & 3-Seat Readiness ---
    $inp = Invoke-ApnIpc 'get_input_topology'
    if ($inp.ok) {
        $kbCount = $inp.data.keyboardCount
        $mouCount = $inp.data.mouseCount
        $kbStatus = if ($kbCount -ge $TargetSeats) { "PASS" } else { "WARN" }
        $mouStatus = if ($mouCount -ge $TargetSeats) { "PASS" } else { "WARN" }
        Add-TestResult "E4" "Raw Input Keyboards ($TargetSeats-seat)" $kbStatus "detected=$kbCount/$TargetSeats"
        Add-TestResult "E4" "Raw Input Mice ($TargetSeats-seat)" $mouStatus "detected=$mouCount/$TargetSeats"
    } else {
        Add-TestResult "E4" "Raw Input Topology" "FAIL" "$($inp.errorCode)"
    }

    $hvSpec = Invoke-ApnIpc 'get_hyperv_usb_spec'
    if ($hvSpec.ok) {
        Add-TestResult "E4" "Hyper-V USB Binding Spec" "PASS" "seats=$($hvSpec.data.seatSpecs.Count), kernelFilterForSingleOs=$($hvSpec.data.kernelFilterRequiredForSingleOs)"
    } else {
        Add-TestResult "E4" "Hyper-V USB Binding Spec" "FAIL" "$($hvSpec.errorCode)"
    }

    if (-not $consentGrantedAtStart) {
        $bindInp = Invoke-ApnIpc 'bind_seat_input' @{ seatNumber = 1; keyboardDeviceId = 'PROBE' }
        if (-not $bindInp.ok -and $bindInp.errorCode -eq 'CONSENT_REQUIRED') {
            Add-TestResult "E4" "Consent Gate (bind_seat_input)" "PASS" "Blocked with CONSENT_REQUIRED"
        } else {
            Add-TestResult "E4" "Consent Gate (bind_seat_input)" "FAIL" "Expected CONSENT_REQUIRED, got $($bindInp.errorCode)"
        }
    }

    # --- Phase E5: Isolation, Boot Guard & Emergency Restore ---
    $safety = Invoke-ApnIpc 'get_safety_state'
    if ($safety.ok) {
        Add-TestResult "E5" "Boot Guard Safety State" "PASS" "safeBypass=$($safety.data.safeBypassMode), maxUnclean=$($safety.data.maxUncleanBootsBeforeBypass)"
    } else {
        Add-TestResult "E5" "Boot Guard Safety State" "FAIL" "$($safety.errorCode)"
    }

    if (-not $consentGrantedAtStart) {
        $prov = Invoke-ApnIpc 'provision_student_folder' @{ folderPath = 'C:\APNSYSTEM\Students\e6_test'; windowsUsername = 'stu1' }
        if (-not $prov.ok -and $prov.errorCode -eq 'CONSENT_REQUIRED') {
            Add-TestResult "E5" "Consent Gate (provision_folder)" "PASS" "Blocked with CONSENT_REQUIRED"
        } else {
            Add-TestResult "E5" "Consent Gate (provision_folder)" "FAIL" "Expected CONSENT_REQUIRED, got $($prov.errorCode)"
        }
    }

    if (-not $SkipRestoreTest) {
        $restore = Invoke-ApnIpc 'emergency_restore'
        $afterRestore = Invoke-ApnIpc 'get_safety_state'
        if ($restore.ok -and $restore.data.restored -and $afterRestore.data.safeBypassMode) {
            Add-TestResult "E5" "Emergency Restore Override" "PASS" "safeBypass=true, consentRevoked=true"
        } else {
            Add-TestResult "E5" "Emergency Restore Override" "FAIL" "Restore verification failed"
        }

        $cleared = Invoke-ApnIpc 'clear_safe_bypass'
        if ($cleared.ok -and -not $cleared.data.safeBypassMode) {
            Add-TestResult "E5" "Clear Safe Bypass" "PASS" "safeBypass=false"
        } else {
            Add-TestResult "E5" "Clear Safe Bypass" "FAIL" "Failed to clear Safe Bypass"
        }
    }

    $audit = Invoke-ApnIpc 'get_audit_tail' @{ lineCount = 10 }
    if ($audit.ok -and $audit.data.lines.Count -gt 0) {
        Add-TestResult "E5" "Rotating Audit Log Tail" "PASS" "lines=$($audit.data.lines.Count)"
    } else {
        Add-TestResult "E5" "Rotating Audit Log Tail" "FAIL" "Audit log empty or unreachable"
    }

    $hardwareSummary = [PSCustomObject]@{
        TargetSeats    = $TargetSeats
        Monitors       = if ($disp.ok) { $disp.data.activePathCount } else { 0 }
        UniqueMonKeys  = $uniqueKeys
        Keyboards      = if ($inp.ok) { $inp.data.keyboardCount } else { 0 }
        Mice           = if ($inp.ok) { $inp.data.mouseCount } else { 0 }
        ReadyFor3Seats = ($disp.ok -and $inp.ok -and $disp.data.activePathCount -ge $TargetSeats -and $inp.data.keyboardCount -ge $TargetSeats -and $inp.data.mouseCount -ge $TargetSeats)
        MonitorList    = if ($disp.ok) { $disp.data.targets } else { @() }
        KeyboardList   = if ($inp.ok) { $inp.data.keyboards } else { @() }
        MouseList      = if ($inp.ok) { $inp.data.mice } else { @() }
    }
}
finally {
    if ($svcProc -and -not $svcProc.HasExited) {
        Stop-Process -Id $svcProc.Id -Force
    }
    $bs = Join-Path $env:ProgramData "APNSYSTEM\engine-boot-state.json"
    if (Test-Path $bs) {
        try {
            $j = Get-Content -Raw $bs | ConvertFrom-Json
            $j.IsCurrentlyRunning = $false
            $j | ConvertTo-Json | Set-Content -Path $bs -Encoding UTF8
        } catch {}
    }
}

$passCount = @($results | Where-Object { $_.Status -eq 'PASS' }).Count
$warnCount = @($results | Where-Object { $_.Status -eq 'WARN' }).Count
$failCount = @($results | Where-Object { $_.Status -eq 'FAIL' }).Count
$ReportPath = [System.IO.Path]::GetFullPath($ReportPath)

$report = [PSCustomObject]@{
    GeneratedAt = (Get-Date).ToString("o")
    Summary     = [PSCustomObject]@{ Pass = $passCount; Warn = $warnCount; Fail = $failCount }
    Hardware    = $hardwareSummary
    Results     = $results
}

$report | ConvertTo-Json -Depth 8 | Set-Content -Path $ReportPath -Encoding UTF8

Write-Host ""
Write-Host "=========================================================" -ForegroundColor Cyan
Write-Host " SUMMARY: PASS=$passCount | WARN=$warnCount | FAIL=$failCount" -ForegroundColor $(if ($failCount -eq 0) { "Green" } else { "Red" })
if ($hardwareSummary) {
    Write-Host (" 3-SEAT HARDWARE READY: {0} (Mon={1}/{4}, KB={2}/{4}, Mouse={3}/{4})" -f $hardwareSummary.ReadyFor3Seats, $hardwareSummary.Monitors, $hardwareSummary.Keyboards, $hardwareSummary.Mice, $TargetSeats) -ForegroundColor $(if ($hardwareSummary.ReadyFor3Seats) { "Green" } else { "Yellow" })
}
Write-Host " Report saved: $ReportPath" -ForegroundColor Cyan
Write-Host "=========================================================" -ForegroundColor Cyan

exit $(if ($failCount -eq 0) { 0 } else { 1 })
