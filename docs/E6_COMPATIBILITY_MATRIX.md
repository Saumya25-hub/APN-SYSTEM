# APNSYSTEM Phase E6 — Compatibility Matrix & 3-Seat Hardware Test Guide

## 1. Automated Verification Harness

Run this single command anytime (before and after plugging in extra monitors/keyboards/mice):

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\verify-engine-e6.ps1 -TargetSeats 3
```

Generates **`e6-verification-report.json`** with:
- Full PASS / WARN / FAIL table across **E0 → E5**
- Exact 3-seat hardware readiness verdict (`Monitors`, `UniqueMonKeys`, `Keyboards`, `Mice`)
- Parsed `VID_xxxx&PID_xxxx` device list & persistent EDID monitor keys

Flags:
- `-TargetSeats <N>` — check readiness for N seats (default: `3`)
- `-SkipBuild` — skip `dotnet build` if already compiled
- `-SkipRestoreTest` — preserve active user consent (skip `emergency_restore` verification)

---

## 2. Windows 10 / 11 / Server Compatibility Matrix

| OS / Edition | Build Floor | Auto-Selected Backend | Multi-Monitor CCD | Raw Input Identify | Service IPC (SY+BA) | Notes |
| :--- | :--- | :--- | :---: | :---: | :---: | :--- |
| **Windows 10 Home** | `19044+` (21H2/22H2) | `ManagedKioskAppSeats` | Yes | Yes | Yes | No Hyper-V / RDP host |
| **Windows 10 Pro / Edu / Ent** | `19044+` (21H2/22H2) | `HyperVVmSeats` *(if VT-x + ≥12GB RAM)* | Yes | Yes | Yes | Needs `Microsoft-Hyper-V-All` |
| **Windows 11 Home** | `22621+` (23H2–26H2) | `ManagedKioskAppSeats` | Yes | Yes | Yes | Upgrade to Pro for VM seats |
| **Windows 11 Pro / Edu / Ent** | `22621+` (23H2–26H2) | `HyperVVmSeats` *(if VT-x + ≥12GB RAM)* | **Verified Live** (`26300.10251`) | **Verified Live** | **Verified Live** (`--console`) | Zero OS patching, Secure Boot ON |
| **Windows Server 2019/2022/2025** | Server | `ServerRdsMultiSession` | Yes | Yes | Yes | Requires RDSH role + RDS CALs |

---

## 3. Physical 3-Seat Setup Checklist (Before Running E6)

1. Connect **all 3 monitors** to GPU outputs (extended desktop mode in Windows).
2. Connect **3 physical USB keyboards** (prefer separate ports or powered USB hub).
3. Connect **3 physical USB mice** (prefer 1 mouse per keyboard/seat).
4. Run `.\scripts\verify-engine-e6.ps1 -TargetSeats 3`.
5. Confirm:
   - `3-SEAT HARDWARE READY: True`
   - All 3 monitors show **3 distinct `PersistentKey`** values (even if two models are identical!).
   - `CCD SDC_VALIDATE (current / extend / clone)` show **`PASS` (`win32Error=0`)**.
   - `FAIL=0`.

---

## 4. 7-Day Soak Test Rubric (School PC Acceptance)

- Zero BSODs or unclean shutdown loops.
- Zero orphaned seat-agent processes after restart/shutdown.
- Unplugging 1 seat's USB keyboard/mouse pauses **only that seat** (`SEAT_INPUT_OFFLINE`) and restores cleanly on replug (`SEAT_INPUT_RESTORED`).
- `scripts\emergency-restore.ps1` recovers normal single-user Windows in `< 10 seconds`.
