# APNSYSTEM — VMware Workstation Seat Engine Phase (`V0`–`V5`)

> **Goal:** True isolated multi-seat desktops on **Windows 10/11 Pro** using official **VMware Workstation (`vmrun.exe -T ws`)** — zero OS patching (`termsrv.dll`), zero unsigned kernel drivers, Secure Boot ON, and real USB keyboard/mouse passthrough (zero 3rd ghost cursor!).

---

## VMware Phase Roadmap (`V0`–`V5`)

| Phase | Name | What Happens | Status |
| :---: | :--- | :--- | :---: |
| **V0** | **Host Prep & Base ISO** | Detect `vmrun.exe` / `vmware.exe`, create 1 clean base VM (Windows 11 or lightweight Linux) with VS Code, Python, Live Server, LibreOffice, Browser | **In Progress (User downloading ISO)** |
| **V1** | **VMware Engine Core** | Official `vmrun.exe -T ws` lifecycle (`Start`, `Stop`, `Suspend`, `List`, `Fullscreen -X`) + safe `.vmx` backup & patching | **Done (`VMwareSeatService.cs`)** |
| **V2** | **USB Passthrough Binding** | Map `Identify`'s `VID_xxxx&PID_xxxx` directly to `usb.autoConnect.deviceN` inside each seat's `.vmx` so Seat 2 KB/Mouse locks exclusively into Seat 2 VM | **Engine Ready (`ApplyUsbAutoConnectRules`)** |
| **V3** | **Monitor Auto-Placement** | Launch each seat VM fullscreen (`vmware.exe -X`) on its assigned physical monitor (`\\.\DISPLAY2`, `\\.\DISPLAY3`, ...) | Next |
| **V4** | **Snapshot Reset & Linked Clones** | 1-click `CreateSnapshot("CleanBaseline")` + `RevertToSnapshot("CleanBaseline")` to wipe student mess in seconds; optional linked clones to save SSD space | **Engine Ready (Snapshot APIs)** |
| **V5** | **2-Seat → N-Seat Lab Soak Test** | Verify 2 simultaneous seats (Seat 1 = Host, Seat 2 = VMware fullscreen), zero ghost cursor, clean reboot & restore | Pending |

---

## How USB Passthrough Works (Zero Ghost Cursor)

1. User runs **Identify** in APNSYSTEM `Seats` tab → captures exact `VID_xxxx&PID_xxxx` for Seat 2 Keyboard & Mouse.
2. `VMwareSeatService.ApplyUsbAutoConnectRules(vmxPath, vidPidList)` creates a `.vmx.bak` backup and writes:
   ```ini
   usb.generic.allowHID = "TRUE"
   usb.autoConnect.device0 = "vid:1A2C pid:2124"
   usb.autoConnect.device1 = "vid:1C4F pid:0048"
   ```
3. When Seat 2 VM powers on, VMware automatically disconnects those two USB devices from Windows Host and routes them **exclusively** inside Seat 2 VM.
4. Result: **Seat 1 uses Host cursor/keyboard on Monitor 1; Seat 2 uses VM cursor/keyboard on Monitor 2.**

---

## Important Sizing & Licensing Notes

- **Windows 11 Guest VM:** Minimum `4096 MB` RAM, `2 vCPUs`, `40 GB` thin-provisioned SSD per VM. Each Windows guest VM requires its own valid Windows license.
- **Linked Clones (Phase V4):** Install the base OS **once**, take a clean snapshot, then create thin linked clones (`Seat2`, `Seat3`...) so each extra seat uses minimal SSD space.
