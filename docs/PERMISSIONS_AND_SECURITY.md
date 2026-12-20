# APNSYSTEM — Permissions, Consent Gate & Security Model

> **Core Rule:** Nothing privileged runs silently. First **explain**, then **user clicks Allow**, then **UAC elevates**, then **audit-logged execution**.

---

## 1. Two-Step Trust Gate (Consent ≠ Admin Rights)

Running as Administrator alone does **NOT** authorize APNSYSTEM to alter a PC. Both checks must pass:

1. **Explicit User Consent (`ConsentRecord`):**
   - User reads the **Permission Manifest** (versioned list of exact actions).
   - User explicitly grants consent (stored in `consent.json` with timestamp, Windows username, manifest version, and SHA-256 hash of the disclosed manifest text).
   - If the manifest version changes in a future update, consent is **re-requested**.
   - User can click **Revoke Consent** at any time to stop the engine and return to read-only scan mode.

2. **Least-Privilege Elevation (UAC):**
   - Daily UI / Read-Only Hardware Scanner: **`asInvoker`** (no UAC spam!).
   - Engine Installer / Service Controller / Display & Policy Apply: **`requireAdministrator`** (separate helper or manifest prompt triggered only when user clicks Apply / Enable Engine).
   - Manifest snippet for future elevated service controller binary:
     ```xml
     <?xml version="1.0" encoding="utf-8"?>
     <assembly manifestVersion="1.0" xmlns="urn:schemas-microsoft-com:asm.v1">
       <trustInfo xmlns="urn:schemas-microsoft-com:asm.v3">
         <security>
           <requestedPrivileges>
             <requestedExecutionLevel level="requireAdministrator" uiAccess="false" />
           </requestedPrivileges>
         </security>
       </trustInfo>
     </assembly>
     ```

---

## 2. Permission Manifest (v1.0 — Disclosed Before Run)

| ID | Permission Scope | Required For | Phase | Reversible? |
| :--- | :--- | :--- | :---: | :---: |
| `read.os_specs` | Read Windows edition, build, CPU, RAM, GPU, hypervisor state via CIM/WMI | PC compatibility check | E0 | N/A (read-only) |
| `read.devices` | Enumerate monitors (CCD/EnumDisplayMonitors) and keyboards/mice (Raw Input) | Hardware listing & Identify | E0 | N/A (read-only) |
| `read.sessions` | Query active Windows sessions (`WTSEnumerateSessionsW`) & SCM service states | Engine diagnostics | E0 | N/A (read-only) |
| `write.appdata` | Write `config.json`, `consent.json`, `engine-scan.json`, and `engine-audit.log` in `%ProgramData%\APNSYSTEM\` | Persist config & audit trail | E0 | Yes (delete folder) |
| `service.control` | Register/start/stop `APNSYSTEM.Service` in Session 0 with DACL-locked Named Pipe | Background engine host | E1 | Yes (uninstall) |
| `display.topology` | Validate & apply monitor layout using `SetDisplayConfig` (with 15s auto-revert) | Per-seat monitor routing | E3 | Yes (auto-revert + restore) |
| `seat.isolation` | Manage seat VMs / student local accounts & NTFS folder ACLs | Student workspace isolation | E4–E5 | Yes (restore script) |

---

## 3. Named Pipe IPC Security (Phase E1 Spec)

- Pipe name: `\\.\pipe\APNSYSTEM.Engine.v1`
- Explicit SDDL DACL:
  - `SY` (`LocalSystem`): Full control
  - `BA` (`BUILTIN\Administrators`): Full control
  - No `Everyone` (`WD`) or `Anonymous` (`AN`) write access!
- Engine never trusts raw command strings; strictly typed, versioned JSON/protobuf RPC messages with schema validation.

---

## 4. Hard Security & Compliance Boundaries (What APNSYSTEM Will NEVER Do)

- **NO** patching or modifying `termsrv.dll` or any Windows system file.
- **NO** disabling Secure Boot, Driver Signature Enforcement (`bcdedit /set testsigning on`), or Windows Defender.
- **NO** bypassing Windows licensing or RDS CAL requirements.
- **NO** silent persistence, hidden processes, or keylogging (Raw Input Identify listens ONLY while the user-triggered banner is active and stops immediately after capture or `Esc`).
