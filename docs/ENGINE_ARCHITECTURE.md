# APNSYSTEM Engine — Deep Windows NT Architecture & Research

> **Status:** Deep Technical Design (Evidence-Backed)  
> **Target OS:** Windows 10 (21H2 / 22H2) & Windows 11 (23H2 / 24H2 / 25H2 / 26H2), plus Windows Server RDSH  
> **Compliance Rule:** **Zero OS patching, zero licensing bypass, zero Secure Boot weakening.** Every component uses documented Microsoft APIs, explicit user consent, and sanctioned execution modes.

---

## 1. Local Machine Ground-Truth Inspection (Observed Facts)

Inspected directly on the development machine via PowerShell/CIM/WMI and **REA (`reverse-engineer-anything`)**:

| Property | Observed Value |
| :--- | :--- |
| **OS** | Microsoft Windows 11 Pro (`10.0.26300`, DisplayVersion `26H2`, UBR `10251`) |
| **EditionID / Type** | `Professional` / `Client` |
| **CPU** | Intel Core i3-14100F (4 Physical Cores / 8 Logical Threads) |
| **RAM** | 31.79 GB |
| **GPU** | NVIDIA GeForce RTX 4060 |
| **HypervisorPresent** | `True` (Hyper-V / VBS active) |
| **Active Sessions (`qwinsta`)** | Session `0` (`services`, Disc), Session `3` (`console`, Active) |
| **Services** | `TermService` (`Stopped`, `Manual`), `UmRdpService` (`Stopped`), `Wms` (`NotInstalled`) |
| **Terminal Server Reg** | `fDenyTSConnections=1`, `fSingleSessionPerUser=1` |
| **Key Binaries** | `termsrv.dll` `10.0.26100.8115`, `winlogon.exe` `10.0.26100.8117`, `user32.dll` `10.0.26100.8117` |

---

## 2. REA Static Binary Evidence Ledger

Every binary below was inspected read-only via **REA** (`inspect_native_exports`, `inspect_analysis_view`, `inspect_pe_imports`). No binary was modified or executed.

| Binary | Size (bytes) | SHA-256 | Exports | Key Evidence / Architectural Meaning | REA Evidence ID |
| :--- | ---: | :--- | ---: | :--- | :--- |
| `C:\Windows\System32\termsrv.dll` | 1,327,104 | `8b04acb1b043a5e9ab80660ba32017520d2d82cb3ac936f2ba356a8badd858cf` | **2** | Only exports `ServiceMain` and `SvchostPushServiceGlobals` — strictly an SCM-hosted service DLL, NOT a public API. Delay-loads `WINSTA.dll`, `WTSAPI32.dll`, `REGAPI.dll`, `SspiCli.dll`, `logoncli.dll`, `samcli.dll`, `profapi.dll`, `api-ms-win-security-lsapolicy-l1-1-0.dll`, `api-ms-win-core-featurestaging-l1-1-0.dll`, `WINTRUST.dll`, `CRYPT32.dll`, `ncrypt.dll` (imphash `2dc041682c5867e169912fe2751a3b4a`). | `ev_74968ad092aeccfcf1d91ae16d393776a7e0f1b26421aea0f60a895c9e361689`, `ev_5aec2324568a07deec4c21e1c723acc03131a61efcf5ee29bdb7d37dc023955a` |
| `C:\Windows\System32\wtsapi32.dll` | 190,952 | `f824638288192b6182e6011cd5d35a043ecee16326ff64a9352cbc6355812912` | **78** | Official session API surface: `WTSEnumerateSessionsW`, `WTSQuerySessionInformationW`, `WTSQueryUserToken`, `WTSConnectSessionW`, `WTSDisconnectSession`, `WTSLogoffSession`, `WTSRegisterSessionNotificationEx`, `WTSEnableChildSessions`, `WTSIsChildSessionsEnabled`, `WTSGetChildSessionId`, `WTSVirtualChannel*`. Also contains undocumented `EXPERIMENTAL_WTSCreateHeadlessSession` / `EXPERIMENTAL_WTSStopHeadlessSession` (MUST NOT rely on these in production). | `ev_faede3269c20409dccb98292745a45334fb51a86bf8a1239618eb33f76c35ece`, `ev_b353ff6901e165762dc793eec1cade2ec74f3af11e861bd98b0d13927ed5c1a9` |
| `C:\Windows\System32\winsta.dll` | 428,560 | `10caa6c81efb9f0662587c70b5548898742cc5d7fe62d328679a0394f6806b2c` | **188** | Internal WinStation & licensing surface (`ServerLicensingGetPolicy`, `ServerLicensingCheck*`, `WinStationConnectEx`, `WinStationCreateChildSessionTransport`, `WinStationCreateHeadlessSession`). Undocumented/internal — engine MUST stay on `wtsapi32.dll` public APIs. | `ev_fd4c2843aa2b20a3869ae5e26ac36b2581b53a72004f6a7a90db510f2acc4419`, `ev_6623116508cb3397453eb10980029edc89118206d845df991c72ec232956bd69` |
| `C:\Windows\System32\hid.dll` | 61,440 | `e8043b16f4d7fd2b815ffd1638d2def7be4c0e0e324fe2dcee3b262bdce0d2ac` | **47** | User-mode HID client library for descriptor/collection inspection. | `ev_f59e4c943ef81f42e2d799895b685f09eca39d59b4337cfaa3cf1f01a68eb3cb` |
| `C:\Windows\System32\drivers\kbdclass.sys` | 114,024 | `3f8174381a7a400268fbcbccd211102bfd443ef7c6dfc9aa6516b13529ce71c8` | **0** | Pure WDM/IRP keyboard class driver (no export directory). Proves OS-level keyboard routing isolation cannot be done by DLL hooking; it requires a signed KMDF upper/lower filter driver or per-VM USB/input routing. | `ev_92661b11732b20868e030b97b611de197b07ae3899013e42be0557e1d5f92307` |
| `C:\Windows\System32\drivers\mouclass.sys` | 109,992 | `8597ecb7daaf1d0018824086fc609bee4e7bd60c1c05cce833355193a11b15f2` | **0** | Pure WDM/IRP mouse class driver (no export directory). Same architectural rule as `kbdclass.sys`. | `ev_c16aac4a1a0966c90a5ee752233ab9018d0bd1f24bc70766fddea68449ad069c` |

> **Critical Limitations (from REA):** Export tables reproduce the PE export directory only; they do not prove runtime reachability, licensing allowance, or stability across Windows Updates.

---

## 3. Official Microsoft NT Kernel & OS Constraints

Based on Microsoft Learn official documentation:

### A. Concurrent Interactive User Sessions & Licensing
| Windows Edition | Default Concurrent Interactive Users | Official Multi-User Path | Legal Constraint |
| :--- | :--- | :--- | :--- |
| **Windows 10 / 11 Home** | **1** | None natively | No RDP host, no Hyper-V, no RDSH. |
| **Windows 10 / 11 Pro / Edu / Ent** | **1** (console or remote; 2nd disconnects 1st) | Hyper-V VMs (separate licensed guest OS per seat) or local multi-workspace shell | Patching `termsrv.dll` violates Microsoft EULA & breaks on Windows Update. |
| **Win 10 / 11 Enterprise multi-session** | Multiple | **Azure Virtual Desktop (AVD) only** | Not licensed for on-prem standalone classroom PCs. |
| **Windows Server (2019/2022/2025)** | **2** (admin only) | **RDSH role + RDS CALs** | Standalone MultiPoint Services role was discontinued after Server 2016/1809; managed under RDS now. |

### B. Child Sessions (`WTSEnableChildSessions`)
- Officially allows **at most 1 active child session** at a time (tied to parent session, auto-terminates with parent, cannot be locked, no logon screen/screensaver).
- **Verdict:** Useful for single-user testing/loopback tooling, **NOT** viable as a 3–5 student classroom multiseat engine.

### C. Session 0 Isolation, Window Stations & Desktops
- **Session 0** runs Windows Services only (`LocalSystem` / service accounts). Zero direct access to physical displays, keyboards, or mice.
- **Interactive Sessions (1, 2, 3...)** own `WinSta0` (interactive window station) and desktops (`winsta0\default`, `winsta0\Winlogon`).
- To launch a sanctioned interactive agent inside a user session from Session 0, the service uses:
  1. `WTSQueryUserToken(sessionId, &hToken)` (requires `SeTcbPrivilege`, held by `LocalSystem`).
  2. `CreateEnvironmentBlock` for the user profile.
  3. `CreateProcessAsUser` with `STARTUPINFO.lpDesktop = "winsta0\\default"`.
  4. Immediately `CloseHandle(hToken)` to avoid token leaks.

### D. Display Subsystem — Official CCD & IddCx APIs
- **CCD API (`user32.dll`):**
  - `GetDisplayConfigBufferSizes` → `QueryDisplayConfig` → `DisplayConfigGetDeviceInfo` (reads exact topology, adapter LUIDs, target IDs, EDID friendly names, scaling, active/inactive paths).
  - `SetDisplayConfig` with `SDC_VALIDATE` first, then `SDC_APPLY` (never blind-apply!).
- **Virtual / Indirect Displays (`IddCx` + UMDF 2):**
  - Official Microsoft model for monitors not attached to physical GPU outputs (USB/network/virtual monitors).
  - Runs in **user mode (Session 0)** — crash does NOT BSOD Windows!
  - Uses `IDDCX_ADAPTER` → `IDDCX_MONITOR` → `IDDCX_SWAPCHAIN` (DirectX/DXGI surfaces).

### E. Input Subsystem — Raw Input vs KMDF Filter Driver Signing
- **User-mode Raw Input API (`GetRawInputDeviceList`, `GetRawInputDeviceInfoW`, `RegisterRawInputDevices`):**
  - **Can** uniquely identify every physical USB keyboard/mouse (`RIDI_DEVICENAME`) and read its events even in background (`RIDEV_INPUTSINK`).
  - **Cannot** prevent Windows `win32k` / `kbdclass.sys` / `mouclass.sys` from merging all physical keyboards/mice onto the single system cursor/focus inside one interactive desktop!
  - Only **one** window per raw input device class can register per process.
- **True OS-Level Input Separation (Kernel Mode):**
  - Requires a **KMDF keyboard/mouse filter driver** (or USB/HID isolation into separate Hyper-V VMs).
  - **Signing Mandate (Windows 10 1607+ & Windows 11 with Secure Boot ON):**
    - Cross-signing is **blocked**.
    - Every kernel-mode `.sys` MUST be **Microsoft Partner Center signed** via:
      - **Attestation Signing** (requires EV Code Signing Cert + Partner Center org account; good for private/school deployment on Win10/11 client), OR
      - **WHQL / HLK Certification** (full Microsoft HLK test suite; required for Windows Update / public retail distribution).
  - **UMDF** is recommended by Microsoft whenever kernel mode isn't strictly required, though legacy keyboard/mouse class filters require KMDF.

---

## 4. APNSYSTEM Engine Architecture (Multi-Layer, Production-Grade)

```mermaid
flowchart TD
    UI["APNSYSTEM Control Panel (WPF, asInvoker)"] -->|"Named Pipe (SDDL-restricted DACL)"| SVC["APNSYSTEM Engine Service (Session 0, LocalSystem)"]
    CONSENT["Permission & Consent Gate (consent.json + audit log)"] --> SVC
    SCAN["OS & Hardware Capability Scanner (CIM/WMI + CCD + WTS + RawInput)"] --> SVC
    SELECT["Backend Strategy Selector"] --> SVC

    SVC --> B1["Backend A: Server RDSH (Win Server + RDS CALs)"]
    SVC --> B2["Backend B: Hyper-V VM Seats (Win 10/11 Pro/Ent)"]
    SVC --> B3["Backend C: Managed Kiosk/Workspace Seats (Win 10/11 Home / Low-RAM)"]

    SVC -->|"WTSQueryUserToken + CreateProcessAsUser"| A1["Seat Agent (Session N, winsta0\\default)"]
    SVC --> WD["Watchdog & Atomic Rollback Engine"]
    WD -->|"Crash / Disconnect Recovery"| SVC
```

### Engine Components (Clear Responsibility Boundaries)
1. **`OsCapabilityScanner`** *(Implemented now in Engine Core)*
   - Probes OS edition/build/UBR, `InstallationType`, CPU/RAM/GPU, hypervisor/VT-x state, SCM service states (`TermService`, `UmRdpService`, `SessionEnv`, `Wms`, `vmms`, `HvHost`), Terminal Server registry (read-only), live `WTSEnumerateSessionsW` sessions, child session status, CCD display paths (`QueryDisplayConfig`), and key binary version fingerprints.
2. **`PermissionConsentService`** *(Implemented now in Engine Core)*
   - Explicit first-run consent manifest (every read, config write, service, and planned future driver/VM action disclosed in plain language).
   - Verifies Administrator elevation (`IsElevated`) separately from user consent.
   - Refuses to start engine mutations until `ConsentRecord` matches current `ManifestVersion`.
   - Writes tamper-evident append-only `engine-audit.log` and supports instant `RevokeConsent()`.
3. **`EngineBackendSelector`** *(Implemented now in Engine Core)*
   - Selects the **only legitimate, rock-solid backend** supported by the target PC's exact Windows edition, hypervisor state, RAM, CPU, and monitor count:
     - **`ServerRdsMultiSession`**: Windows Server with RDSH installed & configured.
     - **`HyperVVmSeats`**: Windows 10/11 Pro/Edu/Ent with Hyper-V/VT-x + ≥12 GB RAM (isolated guest Windows OS per seat — zero EULA violation, true full desktop & app isolation!).
     - **`ManagedKioskAppSeats`**: Windows 10/11 Home or low-spec PCs (single licensed host OS with Raw Input per-seat routing inside cooperative/managed seat apps — zero fake promises!).
     - **`Blocked`**: Missing explicit consent, unsupported OS build (< Win10 21H2), or insufficient hardware.
4. **`ApnEngineService` (Session 0 Windows Service — Phase E2)**
   - Runs under SCM with automatic crash recovery (`SC_ACTION_RESTART` after 5s/15s/60s).
   - Exposes a **DACL-hardened Named Pipe** (`\\.\pipe\APNSYSTEM.Engine.v1`) restricted strictly to `SYSTEM`, `BUILTIN\Administrators`, and authenticated seat-agent logon SIDs.
5. **`DisplayTopologyEngine` (CCD + Optional IddCx — Phase E3)**
   - Captures pre-change CCD snapshot, validates via `SetDisplayConfig(..., SDC_VALIDATE)`, applies atomically, and auto-reverts within 15 seconds if confirmation heartbeat is missed.
6. **`InputIsolationEngine` (Phase E4)**
   - For **`HyperVVmSeats`**: maps USB devices / virtualized input directly to the assigned seat VM (no custom kernel driver needed for dedicated USB hubs/controllers, or Enhanced Session).
   - For **`ManagedKioskAppSeats`**: user-mode Raw Input router (`RIDI_DEVICENAME` → per-seat virtual cursor/keyboard event queue for seat-hosted apps).
   - For **future native kernel-mode single-OS multiseat** (only if business acquires EV cert + Partner Center + HLK): signed KMDF HID filter driver (`kbdclass`/`mouclass` upper filter with Safe-Mode kill switch).
7. **`Watchdog & Rollback Engine` (Phase E5)**
   - Snapshot-before-change for config, display topology, and policies.
   - Safe-Mode / boot-failure auto-disable after 2 consecutive unclean starts.
   - One-click **Emergency Restore** returns PC to normal single-user Windows immediately.

---

## 5. Why This Approach Works Across Windows 10 & Windows 11

- **No fragile byte-patching** → Never breaks on monthly Patch Tuesday updates (like `26100.8115` → `26100.82xx`).
- **No Secure Boot disabling** → Works on modern locked school/office UEFI PCs out of the box.
- **Honest per-OS adaptation** → Automatically detects whether a PC is Win10 Home, Win11 Pro, Win11 Ent, or Windows Server, and enables only the backend that is technically reliable **and** legally compliant.
- **User owns the switch** → Explicit consent gate + UAC elevation + instant revoke/rollback before any system setting is touched.
