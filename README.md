# APNSYSTEM

A Windows 10 & Windows 11 multiseat control panel and engine built on **C# / .NET 10**.

> **Compliance & Design Principle:** Zero OS DLL patching (`termsrv.dll`), zero Secure Boot weakening, zero licensing bypass. Uses only official documented Microsoft APIs (`WTSAPI32`, `CCD`, `Raw Input`, `SCM`, `CIM/WMI`), explicit user consent, and sanctioned execution modes.

---

## Current Progress

### Product Roadmap (7 Phases: 0–6)
- **Phase 0:** Feasibility verification *(Windows edition & multi-session policy check)*
- **Phase 1:** Capacity Checker & Device Lister *(WMI + `EnumDisplayMonitors` + Raw Input)* — **Done**
- **Phase 2:** ASTER-style Seat Manager UI *(4 tabs, Drag-Drop, live `WM_INPUT` Identify, atomic `config.json`)* — **Done**
- **Phase 3:** Multiseat Engine *(see Engine Phases `E0`–`E6` below)* — **In Progress**
- **Phase 4:** Student Lock Policies & Teacher Controls — Pending
- **Phase 5:** Student Software Master Setup — Pending
- **Phase 6:** School PC Live Soak Test — Pending

### Engine Roadmap (7 Phases: E0–E6)
| Phase | Scope | Status |
| :---: | :--- | :--- |
| **E0** | Deep OS/NT/WTS/CCD/SCM Scanner + Explicit Consent Gate + Backend Selector | **Done** |
| **E1** | Session 0 Windows Service (`APNSYSTEM.Service`) + SDDL-hardened Named Pipe IPC + Audit Logger | **Done** |
| **E2** | Session & Process Orchestrator (`WTSQueryUserToken`, `CreateProcessAsUser`, watchdog) | **Done** |
| **E3** | Display Topology Engine (CCD `SetDisplayConfig` + `SDC_VALIDATE` + 15s auto-revert) | **Done** |
| **E4** | Input Routing Backend (Hyper-V USB / Raw Input managed router / optional EV-signed KMDF) | **Done** |
| **E5** | Student Lock, NTFS ACL Isolation & Safe-Mode / Emergency Restore | **Done** |
| **E6** | Windows 10/11 & Server Compatibility Matrix & Automated E2E Verification Harness | **Ready (Baseline Verified)** |

---

## Architecture

- **`APNSYSTEM/`** — WPF Control Panel (`net10.0-windows`, `asInvoker`) + Phase E0 Engine Core (`Engine/`).
- **`APNSYSTEM.Service/`** — Session 0 background Windows Service hosting the SDDL-restricted Named Pipe IPC server (`\\.\pipe\APNSYSTEM.Engine.v1`) and consent-enforced command dispatcher *(added in Phase E1)*.
- **`docs/`** — Deep technical architecture & research:
  - [`docs/ENGINE_ARCHITECTURE.md`](docs/ENGINE_ARCHITECTURE.md) — Windows NT kernel constraints, REA static binary evidence ledger, CCD/IddCx/Raw Input/KMDF signing analysis.
  - [`docs/ENGINE_PHASES.md`](docs/ENGINE_PHASES.md) — Universal PC compatibility matrix & E0–E6 go/no-go gates.
  - [`docs/PERMISSIONS_AND_SECURITY.md`](docs/PERMISSIONS_AND_SECURITY.md) — Two-step trust gate (`Explicit Consent != Admin Rights`), Permission Manifest v1.0, Named Pipe SDDL security.
- **`APNSYSTEM_PLAN.md`** — High-level product plan.

---

## Supported Engine Backends (Auto-Selected per PC)

1. **`ServerRdsMultiSession`** — Windows Server with RDSH role & valid RDS CALs.
2. **`HyperVVmSeats`** — Windows 10/11 Pro / Education / Enterprise with VT-x/Hyper-V & ≥12 GB RAM.
3. **`ManagedKioskAppSeats`** — Windows 10/11 Home or low-RAM fallback (cooperative managed workspace).

---

## Quick Start (Dev)

```powershell
# Build
dotnet build APNSYSTEM.slnx -c Debug

# Run Phase E0 read-only OS/NT/WTS/CCD/SCM deep scan (exports engine-scan.json)
.\APNSYSTEM\bin\Debug\net10.0-windows\APNSYSTEM.exe --engine-scan

# Run Phase E6 full automated E0-E5 verification harness (target: 3 physical seats)
powershell -ExecutionPolicy Bypass -File .\scripts\verify-engine-e6.ps1 -TargetSeats 3

# Enable Hyper-V for isolated multi-desktop seats on Windows 10/11 Pro/Edu/Ent (Admin + reboot)
powershell -ExecutionPolicy Bypass -File .\scripts\enable-hyperv.ps1

# Emergency standalone recovery (works even if UI/service is crashed)
powershell -ExecutionPolicy Bypass -File .\scripts\emergency-restore.ps1
```

---

## Security & Privacy Notice

- Daily UI and read-only scans run as **`asInvoker`** (no UAC spam).
- Privileged actions require **both** explicit user consent (`consent.json` tied to SHA-256 hash of Permission Manifest v1.0) **and** UAC Administrator elevation.
- Raw Input `Identify` listens **only** while the user-triggered banner is visible and stops immediately after capture or `Esc`.
