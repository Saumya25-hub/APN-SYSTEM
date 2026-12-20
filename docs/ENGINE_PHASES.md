# APNSYSTEM Engine — Universal PC Execution Phases (E0–E6)

> Focus: **Engine only** (UI/UX stays secondary until the engine is proven across Windows 10 & 11).

---

## Phase Overview

| Phase | Name | Goal | Status |
| :---: | :--- | :--- | :--- |
| **E0** | **Deep Scan & Consent Gate** | Read-only NT/OS/WTS/CCD/SCM/Hardware scanner + explicit user permission gate + backend selector | **Building Now** |
| **E1** | **Service Host & Secure IPC** | Session 0 Windows Service (`APNSYSTEM.Service`), SCM recovery policy, SDDL-restricted Named Pipe IPC, audit logger | Next |
| **E2** | **Session & Process Orchestrator** | Official `WTSEnumerateSessionsW`, `WTSQueryUserToken`, `CreateProcessAsUser`, per-seat sandboxed agent lifecycle, crash watchdog | Planned |
| **E3** | **Display Topology Engine (CCD)** | Full `QueryDisplayConfig` / `SetDisplayConfig` (`SDC_VALIDATE` → `SDC_APPLY` → 15s auto-revert), EDID-based persistent monitor IDs | Planned |
| **E4** | **Input Routing Backend** | Backend-specific input isolation: (a) Hyper-V USB/input mapping, (b) Raw Input managed-seat router, (c) Optional EV-signed KMDF filter | Planned |
| **E5** | **Student Lock & Recovery Guard** | NTFS folder ACL isolation, template reset, Windows Policy/AppLocker profiles, Safe-Mode kill switch & emergency single-user restore | Planned |
| **E6** | **Win10/11 Compatibility Matrix Test** | Automated test harness on Win10 22H2 Home/Pro, Win11 23H2/24H2/26H2 Pro, and Windows Server RDSH (7-day soak test) | Final |

---

## How the Engine Runs on Any PC (Universal Boot-to-Seat Pipeline)

```mermaid
flowchart LR
    S1["1. Launch & Consent Check"] --> S2["2. Deep OS/HW Scan (E0)"]
    S2 --> S3["3. Backend Selection"]
    S3 --> S4["4. Pre-Flight Snapshot & Backup"]
    S4 --> S5["5. Elevation Gate (UAC / Service)"]
    S5 --> S6["6. Start Engine Backend"]
    S6 --> S7["7. Watchdog & Health Heartbeat"]
    S7 -->|"Fault / Unclean Boot"| S8["8. Auto-Rollback to Single-User"]
```

### Step-by-Step PC Compatibility Rules

1. **Windows 10 / 11 Home**
   - `Hyper-V` unavailable, `TermService` host unavailable, single interactive session enforced by OS.
   - Scanner selects **`ManagedKioskAppSeats`** (or recommends upgrading to Pro for Hyper-V VM seats).
   - Zero fake claims, zero OS patching.

2. **Windows 10 / 11 Pro / Education / Enterprise**
   - Checks `HypervisorPresent` / `VirtualizationFirmwareEnabled`, `vmms` service, RAM, CPU threads, monitor count.
   - **If Hyper-V capable + RAM ≥ 12 GB + Monitors ≥ 2:** selects **`HyperVVmSeats`** (each student seat gets an isolated, legal Windows/Linux guest VM bound to its assigned monitor and USB peripherals; GPU-PV optional for smooth VS Code/browser performance).
   - **If RAM < 12 GB or Hyper-V disabled:** selects **`ManagedKioskAppSeats`** and lists exact BIOS/Windows steps to unlock `HyperVVmSeats`.

3. **Windows Server (2019 / 2022 / 2025)**
   - Detects `InstallationType == "Server"`, `TermService`, and RDSH role readiness.
   - Selects **`ServerRdsMultiSession`** (uses official RDSH + RDS CALs + `WTS` APIs).

---

## Strict Go / No-Go Gates Per Phase

- **E0 → E1 Gate:**
  - `OsCapabilityScanner` returns real OS, SCM, WTS, CCD, binary-version, and hardware data with 0 unhandled exceptions on both standard user and admin tokens.
  - `PermissionConsentService` blocks engine start when consent is missing/revoked and logs every decision.
  - Diagnostic bundle (`engine-scan.json`) exports cleanly.
- **E1 → E2 Gate:**
  - Named pipe rejects non-admin/unauthorized clients (verified with access-denied test).
  - SCM kills & auto-restarts service cleanly within 5 seconds.
- **E2 → E3 Gate:**
  - Session Agent spawns inside interactive session with zero token handle leaks (`CloseHandle` verified).
- **E3 → E4 Gate:**
  - Display change validates with `SDC_VALIDATE` and auto-reverts if confirmation heartbeat is withheld.
- **E4 → E5 Gate:**
  - Typing on Seat 1 keyboard and clicking Seat 1 mouse never affects Seat 2 for 1,000 consecutive events.
- **E5 → E6 Gate:**
  - Emergency Restore restores normal single-user Windows in < 10 seconds, even after simulated crash.
- **E6 Release Gate:**
  - Zero BSODs, zero orphaned processes, zero stuck displays over a 7-day classroom soak test.

---

## What Happens When Hardware Changes (Hot-Plug / Reboot)

- **Monitor moved to different GPU port:** CCD matches by **EDID target identity** (manufacturer + product code + serial where present) rather than fragile `\\.\DISPLAY1` ordering.
- **Keyboard/Mouse moved to different USB port:** Raw Input `RIDI_DEVICENAME` detects mismatch, flags seat as **`DEVICE_OFFLINE`**, pauses only that seat (does not crash other seats), and prompts teacher to re-Identify.
- **PC reboot after crash:** Boot counter in `state.json` detects 2 consecutive unclean starts → engine enters **Safe Bypass Mode** and boots straight into normal single-user Windows.
