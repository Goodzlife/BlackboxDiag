# BlackboxDiag — Hardware Diagnostics & Blackbox Crash Telemetry

[![Platform](https://img.shields.io/badge/Platform-macOS%20%7C%20Windows%20x64-3B63F6?style=flat-square)](#ดาวน์โหลดและติดตั้ง-download--install)
[![Release](https://img.shields.io/badge/Version-v1.0.0-15803D?style=flat-square)](#ดาวน์โหลดและติดตั้ง-download--install)
[![Stack](https://img.shields.io/badge/Stack-Electron%20%7C%20.NET%208%20WPF%20%7C%20C%23-0D9488?style=flat-square)](#สถาปัตยกรรมและโครงสร้างโปรเจกต์)
[![License](https://img.shields.io/badge/License-MIT-64748B?style=flat-square)](LICENSE)

**BlackboxDiag** คือระบบตรวจสอบและวินิจฉัยเสถียรภาพฮาร์ดแวร์คอมพิวเตอร์แบบ **กล่องดำ (Flight-Recorder Telemetry)** พัฒนาตามเอกสาร **Software Requirements Specification (SRS) Version 1.0** เพื่อเปลี่ยนการเดาอาการเครื่องดับกะทันหัน จอฟ้า BSOD ภาพค้าง หรือไฟตก ให้เป็นการวิเคราะห์จาก **หลักฐานเชิงประจักษ์ (Empirical Evidence)** ทั้งข้อมูลเซนเซอร์วินาทีสุดท้ายก่อนดับและไฟล์ Crash Dump / Event Log ระดับเคอร์เนล

ออกแบบหน้า **UX/UI แนวทาง 2026 ("Calm Precision")** ที่เรียบง่าย สบายตา ลดแสงจ้า ใช้งานได้ทันทีทั้ง **Porcelain Light Mode** และ **Nordic Slate Dark Mode** พร้อมตัวติดตั้งสำเร็จรูปสำหรับทั้ง **macOS** และ **Windows**

---

## จุดเด่นและความสามารถหลัก (SRS Compliance Matrix)

| รหัส | โมดูล / ฟังก์ชัน | รายละเอียดการทำงาน |
| :--- | :--- | :--- |
| **FR-01** | **Low-Level Telemetry** | อ่านค่าเซนเซอร์แบบ Real-Time ทุก **1,000 ms** ได้แก่ อุณหภูมิ CPU/GPU, โหลดการประมวลผล (%), แรงดันไฟ (`VCore`, ราง `+12V`, `+5V`, `+3.3V`), ความเร็วรอบพัดลม (Fan RPM) และการใช้หน่วยความจำ (RAM) รองรับทั้ง Windows (LibreHardwareMonitor Ring-0 / WMI / `nvidia-smi`) และ macOS (IOKit `AppleSmartBattery`, `vm_stat`, `pmset`) |
| **FR-02** | **Flush-Safe Blackbox** | บันทึกประวัติ Telemetry ลงไฟล์ **Rolling CSV (จำกัดขนาด 50 MB)** แบบ Unbuffered ด้วย `FileOptions.WriteThrough` / `O_SYNC` พร้อมสั่ง `Flush(flushToDisk: true)` / `fsyncSync()` ทุกวินาที การันตีข้อมูลวินาทีสุดท้ายไม่สูญหายแม้ไฟตัดกะทันหัน |
| **FR-03** | **Modular Stress Test Engines** | ชุดคำสั่งจำลองภาระงานแยก 4 โมดูล:<br>1. **CPU:** AVX2/FMA SIMD Multi-core Floating-Point Worker<br>2. **RAM:** Buffer Pattern Inversion (`0xAA/0x55`, `0xFF/0x00`) & Bit-Flip Verification<br>3. **GPU:** DirectX 11 HLSL Compute Shaders (Windows Native) & Hardware-Accelerated WebGL2 Compute Shaders (Cross-Platform)<br>4. **Storage:** Multi-threaded `WriteThrough` / `O_SYNC` I/O Burst พร้อมตรวจทานข้อมูลและลบไฟล์ชั่วคราวอัตโนมัติ |
| **FR-04** | **Post-Mortem Analyzer** | สแกน **Windows Event Log (ID `41`, `1001`, `18`, `19`)** และแกะไฟล์ **Minidump (`.dmp`)** ผ่าน WinDbg SDK (`dbgeng.dll`) + Binary Parser เพื่อดึง BugCheck Code และ Offending Driver (เช่น `nvlddmkm.sys`) และรองรับการสแกน **macOS DiagnosticReports (`.panic`, `.ips`)** |
| **FR-05** | **Correlation Engine** | นำค่าเซนเซอร์วินาทีสุดท้ายก่อนดับจาก Blackbox CSV มาวิเคราะห์เชื่อมโยงกับ Event Log และ Crash Dump เพื่อจำแนกต้นตอความผิดปกติอัตโนมัติตาม **Diagnostic Heuristics Matrix** |
| **FR-06** | **2026 Modern HUD Dashboard** | หน้าต่าง Standalone Dashboard แสดงกราฟอุณหภูมิ **Rolling 60 วินาที** แบบ Non-blocking UI, ตัวเลข Tabular ไม่สั่น, ปุ่มสั่งเริ่ม/หยุด Stress Test ทันที, สลับธีมสว่าง/มืด และส่งออกรายงาน JSON |
| **NFR** | **Privilege, Overhead & Installer** | • สิทธิ์ Administrator (`app.manifest: requireAdministrator` และ NSIS `perMachine / allowElevation`)<br>• ออกแบบ Low-Overhead สำหรับโหมด Monitoring ปกติ (เป้าหมาย CPU `< 1%`, RAM `< 80 MB`)<br>• ตัวติดตั้ง Windows (NSIS & Inno Setup) ตั้งค่า Registry `HKLM\SYSTEM\CurrentControlSet\Control\CrashControl` (`CrashDumpEnabled = 3`, `AutoReboot = 0`) ให้อัตโนมัติ |

---

## ตรรกะการวิเคราะห์ความล้มเหลว (Diagnostic Heuristics Matrix)

| รูปแบบอาการที่ตรวจพบ | ตัวชี้วัดใน Log วินาทีสุดท้าย | ผลการวินิจฉัยและข้อเสนอแนะอัตโนมัติ |
| :--- | :--- | :--- |
| **เครื่องดับวูบทันที** (Event ID `41`) | CPU หรือ GPU Temp **≥ 95.0°C** | **Thermal Protection Triggered:** ระบบตัดไฟฉุกเฉิน ให้ตรวจสอบซิลิโคน พัดลม หรือปั๊มน้ำระบายความร้อน |
| **เครื่องดับวูบทันที** (Event ID `41`) | อุณหภูมิปกติ แต่ราง **+12V < 11.40V** | **Power Supply Failure / Transient Drop:** PSU จ่ายกระแสไม่ไหวเมื่อดึงโหลดสูง หรือสายไฟหลวม |
| **ภาพค้าง / Memory Exception** | พบ **Bit-Flip** ใน Worker Buffer หรือ **WHEA ID `18/19`** | **RAM / Memory Controller Fault:** ตรวจสอบความเข้ากันได้ของ XMP/EXPO หรือความเร็วบัสแรม |
| **จอฟ้า BSOD** (Event ID `1001`) | Minidump ชี้เป้า Driver (เช่น `nvlddmkm.sys`) | **Driver Conflict / Corruption:** แนะนำให้ใช้ DDU คลีนไดรเวอร์ใน Safe Mode และติดตั้งเวอร์ชันเสถียร |

---

## ดาวน์โหลดและติดตั้ง (Download & Install)

สามารถดาวน์โหลดไฟล์ตัวติดตั้งพร้อมใช้งานได้จากหน้า **[GitHub Releases (v1.0.0)](../../releases/latest)**:

| ระบบปฏิบัติการ | ไฟล์ตัวติดตั้ง | วิธีใช้งาน |
| :--- | :--- | :--- |
| **macOS (Apple Silicon M1/M2/M3/M4)** | `BlackboxDiag-1.0.0-macOS-arm64.dmg` | เปิดไฟล์ `.dmg` แล้วลาก **BlackboxDiag** ลงโฟลเดอร์ `Applications` |
| **macOS (Intel x64)** | `BlackboxDiag-1.0.0-macOS-x64.dmg` | เปิดไฟล์ `.dmg` แล้วลาก **BlackboxDiag** ลงโฟลเดอร์ `Applications` |
| **Windows 10 / 11 (x64)** | `BlackboxDiag-Setup-1.0.0-Windows-x64.exe` | ดับเบิลคลิกรันตัวติดตั้ง (ตั้งค่า Registry Minidump และปิด Auto-Reboot ให้อัตโนมัติ) |

> **หมายเหตุสำหรับ macOS:** เนื่องจากเป็น Unsigned Build หากเปิดครั้งแรกแล้ว macOS Gatekeeper แจ้งเตือน ให้คลิกขวาที่ `BlackboxDiag.app` → เลือก **Open** (หรือไปที่ *System Settings → Privacy & Security → Open Anyway*)

---

## สถาปัตยกรรมและโครงสร้างโปรเจกต์

```text
BlackboxDiag/
├── desktop/                     # Cross-Platform Desktop App (macOS & Windows)
│   ├── src/
│   │   ├── main.js              # Electron Main Process & 1,000 ms Telemetry Loop
│   │   ├── preload.js           # Secure IPC Context Bridge
│   │   ├── core/
│   │   │   ├── blackboxLogger.js      # FR-02: Rolling 50MB CSV (O_SYNC + fsyncSync)
│   │   │   ├── telemetryProvider.js   # FR-01: macOS IOKit/sysctl & Windows WMI/nvidia-smi
│   │   │   ├── stressManager.js       # FR-03: Stress Test Coordinator & Worker Pool
│   │   │   ├── postMortemAnalyzer.js  # FR-04/05: Event Log, Minidump/Panic & Heuristics Matrix
│   │   │   └── workers/               # CPU, RAM Bit-Flip & Storage I/O Worker Threads
│   │   └── renderer/                  # FR-06: 2026 Modern UI + WebGL2 GPU Compute Shader
│   ├── build/
│   │   ├── installer.nsh              # Windows NSIS Hook (Registry CrashControl)
│   │   └── generate_icons.py          # App Icon Generator (.png / .icns / .ico)
│   └── test/core.test.js              # Automated Core Unit Tests
├── src/                         # Native Windows .NET 8 / C# / WPF Solution
│   ├── BlackboxDiag.Core/       # Core Telemetry, FlushSafeBlackbox, Stress & Correlation
│   ├── BlackboxDiag.Hardware/   # LibreHardwareMonitorLib Ring-0 + DirectX 11 Compute Shaders
│   └── BlackboxDiag.App/        # WPF + LiveCharts2 Dashboard + UAC app.manifest
├── tests/BlackboxDiag.Tests/    # xUnit Test Suite (.NET 8)
├── installer/BlackboxDiag.iss   # Inno Setup Script for Native .NET Windows Build
├── scripts/build-windows.ps1    # Automated Windows .NET Build & Package Script
└── preview/index.html           # Standalone Interactive Web Preview
```

---

## สำหรับนักพัฒนา (Build from Source)

### 1. Cross-Platform Desktop App (macOS & Windows)
```bash
cd desktop
npm install
npm test              # รัน Unit Tests (FR-02, FR-04, FR-05)
npm start             # เปิดใช้งานในโหมดพัฒนา
npm run build:mac     # สร้าง macOS .dmg
npm run build:win     # สร้าง Windows x64 Setup .exe
```

### 2. Native Windows .NET 8 / WPF Build
ต้องใช้เครื่อง Windows 10/11 (x64) ที่ติดตั้ง **.NET 8 SDK**:
```powershell
.\scripts\build-windows.ps1
# เพิ่ม -BuildInstaller หากติดตั้ง Inno Setup 6 เพื่อสร้างไฟล์ติดตั้งจาก BlackboxDiag.iss
```

---

## License

เผยแพร่ภายใต้สัญญาอนุญาต [MIT License](LICENSE)
