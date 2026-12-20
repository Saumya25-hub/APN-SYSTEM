# ASTER v2.70.6.2 — Read-Only Architectural Study (via REA)

> **Scope & Compliance:** Strictly **read-only metadata analysis** (directory layout, SCM service/driver registration, PE Authenticode certificate chain, PE export/import tables via REA). **Zero decompilation, zero license inspection/bypass, zero proprietary code copied.**

---

## 1. High-Level Installed Layout (`G:\ASTER` & System32)

| Layer | Binary / Component | Size | Role (Observed) |
| :--- | :--- | ---: | :--- |
| **UI Control Panel** | `mutectl.exe` + `Qt6*.dll` | 12.6 MB | Qt6 desktop GUI (`General settings`, `Workplaces`, `About`) |
| **Session 0 Service** | `mutesv.exe` (`MUTESV_SERVICE`, `Auto`, `Running`) | 43 KB | User-mode Windows Service importing `ADVAPI32`, `KERNEL32`, `ntdll` |
| **Service Helper DLL** | `mutesv.dll` | 107 KB | Service runtime module |
| **Kernel Boot Driver** | `C:\WINDOWS\system32\DRIVERS\mutenx.sys` (`MUTENX_SERVICE`, `Boot`, `Running`) | 162 KB | Core x86_64 kernel driver (`0` exports) |
| **Kernel Support DLLs** | `mutenx.dll`, `mutectl.dll`, `mute32.dll`, `mute64.dll` | 13–462 KB | User-mode control & helper libraries |
| **Setup / Diagnostics** | `mutewizard.exe` | 659 KB | Wizard/diagnostic utility |
| **Licensing (Untouched)** | `mutelic.exe`, `grdlicinfo.dll`, `grdsetup.exe` | — | Guardant/commercial licensing *(not inspected)* |
| **Registry Presets** | `G:\ASTER\Regpatches\*.reg` | — | Optional OS behavior toggles (e.g., `HwSchModeON/OFF`, `disableARSO`, `enableVidPN`, `AllGPUAccess`, `sameuser0/1/2`) |

---

## 2. REA Certificate Evidence (`mutenx.sys`)

- **Evidence ID:** `ev_ed351a2f1aed9033c0e7962e90e7b1928cbf0551115e47451e948d22c394981a`
- **File:** `C:\WINDOWS\system32\DRIVERS\mutenx.sys` (`161,984` bytes, `pe32-plus`, `x86_64`)
- **SHA-256:** `2533fc7b4782305885293f8efe24afd870ffd1af39392071f7cedae5b5ec1c85`
- **Certificate Chain (Observed):**
  - **Subject:** `Microsoft Windows Hardware Compatibility Publisher`
  - **Issuer:** `Microsoft Windows Third Party Component CA 2014`
  - **Root:** `Microsoft Root Certificate Authority 2010`
  - **Algorithm:** `sha256WithRSAEncryption`
  - **Validity:** `2026-05-13` → `2027-05-11`
- **Key Architectural Fact:** This proves ASTER signs its kernel driver through **Microsoft Partner Center (Attestation / WHQL)** so Windows 10/11 loads it cleanly with **Secure Boot ON**.

> *REA Limitation:* Certificate structure is decoded only; cryptographic chain/timestamp validity is not re-verified offline.

---

## 3. REA PE Import Evidence (`mutenx.sys` & `mutesv.exe`)

- **`mutenx.sys` Imports** (`ev_fe42ca2de5f93ebfb066d416f3a2fa6172760be7f37006cc0ac2540555ca10ee`, `0` exports):
  1. **`ntoskrnl.exe` (192 functions):**
     - **Device Stack & PnP:** `IoAttachDeviceToDeviceStack`, `IoGetLowerDeviceObject`, `IoGetAttachedDeviceReference`, `IoRegisterPlugPlayNotification`, `IoGetDeviceInterfaces`, `IoGetDeviceProperty`, `IoSetDevicePropertyData`, `IoCreateDriver`.
     - **Sessions & Processes:** `PsSetCreateProcessNotifyRoutine`, `PsSetLoadImageNotifyRoutine`, `PsGetProcessSessionId`, `PsGetCurrentProcessSessionId`, `ZwOpenSession`, `IoGetContainerInformation`, `IoRegisterContainerNotification`.
     - **Safe-Mode Awareness:** `InitSafeBootMode` (prevents lockout during Safe Mode recovery).
     - **Registry Filtering:** `CmRegisterCallback`, `CmUnRegisterCallback`.
     - **Power / Shutdown:** `PoRegisterSystemState`, `IoRegisterShutdownNotification`, `ZwPowerInformation`.
  2. **`FLTMGR.SYS` (7 functions):** Filesystem Minifilter (`FltRegisterFilter`, `FltStartFiltering`, volume context helpers).
  3. **`msrpc.sys` (4 functions):** Kernel-to-user-mode RPC (`RpcBindingCreateW`, `NdrClientCall2`).
  4. **`watchdog.sys` (1 function):** `SMgrGdiCallout` (Windows graphics/display session manager callout).
  5. **`cng.sys` (9 functions):** Kernel crypto/integrity verification (`BCryptHashData`, `BCryptVerifySignature`).
- **`mutesv.exe` Imports** (`ev_a43da29c7bbc4d3b4b75b0b50fd248a5739144fc459fc7e55907e8d041db1ee7`):
  - Minimal SCM host importing only `ADVAPI32.dll`, `KERNEL32.dll`, `ntdll.dll`.

---

## 4. Architectural Comparison: ASTER vs APNSYSTEM

```mermaid
flowchart LR
    subgraph ASTER["ASTER v2.70.6.2 (Commercial Kernel Stack)"]
        A1["mutectl.exe (Qt6 UI)"] --> A2["mutesv.exe (MUTESV_SERVICE)"]
        A2 <-->|"msrpc.sys"| A3["mutenx.sys (Boot Kernel Driver, MS-Signed)"]
        A3 --> A4["ntoskrnl + FLTMGR + watchdog.sys"]
    end

    subgraph APN["APNSYSTEM (Our Clean-Room Architecture)"]
        P1["APNSYSTEM.exe (WPF UI)"] -->|"SDDL Named Pipe (SY+BA)"| P2["APNSYSTEM.Service.exe (Session 0)"]
        P2 --> P3["WTS + CCD + RawInput + NTFS ACL + SafeBypass"]
    end
```

### Key Takeaways for Building Our Own Multiseat Engine
1. **Control Panel + Session 0 Service:** Identical 3-tier split (`UI` → `Service` → `OS/Engine`). Our `APNSYSTEM.exe` + `APNSYSTEM.Service` already matches this cleanly.
2. **Safe-Mode Kill Switch:** ASTER checks `InitSafeBootMode` at boot — our `StudentIsolationEngine` already implements **2-unclean-boot Safe Bypass** + `emergency-restore.ps1`.
3. **Why ASTER Has Zero 3rd Ghost Cursor:** It loads a **Microsoft Partner Center-signed Boot-start kernel driver (`mutenx.sys`)** hooking PnP device stacks + `SMgrGdiCallout` + session notifications.
4. **What APNSYSTEM Would Need to Match That Kernel Tier:**
   - Dedicated **C/C++ WDK kernel driver** (KMDF device stack filter)
   - **EV Code Signing Certificate + Microsoft Partner Center account** (Attestation or HLK/WHQL signing)
   - **Windows 10/11 update regression lab** (since kernel/display internals can change across builds).
