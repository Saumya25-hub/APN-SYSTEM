# APNSYSTEM — Project Plan & Architecture

ASTER-jaisa multiseat control panel jo ek hi Windows PC ke hardware (monitors, keyboards, mice) ko multiple independent student **seats** me baantta hai.

---

## 1. Current Workspace Scan

- **Path:** `G:\ATOMSPCSNETWORK\APNSYSTEM`
- **Solution:** `APNSYSTEM.slnx` (Visual Studio v18)
- **Project:** `APNSYSTEM/APNSYSTEM.csproj`
- **Stack:** C# / WPF (`UseWPF=true`)
- **Target Framework:** `net10.0-windows` (`OutputType=WinExe`, `Nullable=enable`, `ImplicitUsings=enable`)
- **Current State:** Fresh blank WPF template (`App.xaml`, `App.xaml.cs`, `MainWindow.xaml`, `MainWindow.xaml.cs`, `AssemblyInfo.cs`). Koi custom code, NuGet package ya config file abhi nahi hai.

---

## 2. Main Screen Layout (ASTER-style)

4 main tabs: **`Seats`** | **`Students`** | **`Settings`** | **`About`**

```text
┌─ APNSYSTEM ─────────────────────────────────────────────┐
│ [Seats]  [Students]  [Settings]  [About]                │
├──────────────┬──────────────────────────────────────────┤
│ SYSTEM       │   Seat 1        Seat 2        Seat 3     │
│ (is PC ka    │  ┌──────┐      ┌──────┐      ┌──────┐   │
│ hardware)    │  │ 🖥   │      │ 🖥   │      │ 🖥   │   │
│              │  │Mon 1 │      │Mon 2 │      │Mon 3 │   │
│ Spare Mon    │  └──────┘      └──────┘      └──────┘   │
│ Spare KB     │  ⌨ KB-1       ⌨ KB-2       ⌨ KB-3      │
│ Spare Mouse  │  🖱 Mouse-1    🖱 Mouse-2    🖱 Mouse-3   │
│ USB Tree     │  User: stu1    User: stu2    User: stu3  │
├──────────────┴──────────────────────────────────────────┤
│ Capacity: 5 seats safe (RAM 11 | CPU 4 | Display 5)     │
│ [Apply]  [Help]  [Exit]                                 │
└─────────────────────────────────────────────────────────┘
```

- **Left Panel (`SYSTEM`):** PC ke saare connected monitors, keyboards, mice aur USB tree ki list. Unassigned devices **Spare** me dikhenge.
- **Right Panel (`Seats`):** Har seat ek card/box hai. Devices ko left panel se drag-and-drop karke seat me assign kiya jaata hai.
- **Bottom Bar:** Live **Capacity Checker** output (RAM / CPU / Display limits ke basis par safe seat count) + `Apply`, `Help`, `Exit` buttons.

---

## 3. Core Workflows

### A. One-Time Setup (Teacher / Admin)
1. Software open karo — monitors, keyboards, mice aur USB devices automatically detect & list hote hain.
2. **Identify Button:** e.g., *"Seat 1 ka keyboard pehchano"* dabao, phir us physical keyboard pe koi key press karo. Mouse ke liye bhi same. Isse galat monitor-keyboard-mouse pairing nahi hoti.
3. **Students Tab:** Har seat ke liye Windows user (`stu1`, `stu2`, ...) aur uska allowed folder configure karo.
4. **Apply** dabao — config JSON save hota hai; restart ke baad settings active hoti hain.

### B. Daily Use (Students)
- PC on hone par har monitor pe apna login screen aata hai.
- Student apne keyboard-mouse se login karta hai.
- Sirf apna desktop, VS Code aur apna assigned folder dikhta hai.
- Doosre student ki seat/files access nahi kar sakta, aur install/delete permissions restricted hoti hain.

### C. Teacher Controls
- Individual seat **ON / OFF / Reset** (hang hone par).
- **Lock all seats** (explanation ke dauran).
- Monitor karna ki kis seat par kya open hai.
- Student ke folder ko default state par reset karna.

---

## 4. Internal Architecture

| Component | Responsibility | Phase |
| :--- | :--- | :--- |
| **UI (WPF)** | ASTER-like screens, tabs, drag-drop, Identify flow, buttons | Phase 1–2 |
| **Capacity Checker** | PC specs (RAM, CPU, displays/ports) read karke safe seat count calculate karna | Phase 1 |
| **Config Store (JSON)** | Mapping save/load karna (`Seat 1 = Mon 1 + KB-1 + Mouse-1 + stu1`) | Phase 2 |
| **Multiseat Engine** | Real multi-session management aur raw input routing per seat | Phase 3 (Phase 0 result par dependent) |
| **Student Lock & Policies** | Restricted Windows accounts, permissions, folder isolation, teacher controls | Phase 4 |

---

## 5. Development Roadmap (Total 7 Phases: 0–6)

| Phase | Kya hoga | Owner | Status |
| :---: | :--- | :--- | :--- |
| **0** | **Feasibility Test:** Windows Edition check aur 2-user RDP / multi-session test | User (no code) | **Pending (Next)** |
| **1** | **Capacity Checker:** PC specs padhna (RAM/CPU/Display), safe seat count batana, connected keyboards/mice/monitors list karna | Coder | **Ready to start** |
| **2** | **Seat Manager:** ASTER-jaisi UI screen, drag-drop devices to seats, Identify button, JSON config save/load | Coder | After Phase 1 |
| **3** | **Engine:** Asli alag sessions aur input routing per seat | Coder + User test | Depends on Phase 0 |
| **4** | **Student Lock & Teacher Panel:** Restricted accounts, Windows policies, seat ON/OFF/Reset, Lock all, folder reset | Coder + Windows policies | After Phase 3 |
| **5** | **Student Software Setup:** Master setup (VS Code, Python, Live Server, offline Bootstrap, LibreOffice, Paint) | User | After Phase 4 |
| **6** | **School PC Live Test:** Pehle 4 seats, phir 5 seats — 1 week real usage & audit | User + Audit | Final |

---

## 6. Key Risks & Rules

1. **Sabse risky Phase 3 hai:** Phase 0 ka result decide karega ki Engine kaise banega (ya native approach feasible hai ya nahi). Isliye Phase 0 pehle verify karo.
2. **Phase 1 & 2 independent hain:** Phase 0 test ke parallel me Capacity Checker aur WPF UI banaya ja sakta hai.
3. **Phase-by-phase gate:** Har phase ke baad build + test + audit hoga, tabhi agle phase par jaana hai.

---

## 7. Immediate Next Steps

1. **User:** Phase 0 run karo — Windows Edition (`winver` / `systeminfo`) check karo aur 2 users ke saath multi-session/RDP test ka result share karo.
2. **Coder (Phase 1):** Existing blank WPF project (`net10.0-windows`) me:
   - PC specs (Total RAM, CPU cores/threads, display adapters/monitors) read karo.
   - Connected keyboards, mice, monitors enumerate karo (e.g., WMI / Raw Input / SetupAPI).
   - Safe seat count calculate aur display karo.
   - Clean UI foundation ready karo jo Phase 2 ke ASTER-style layout me extend ho sake.
