'use strict';

const fs = require('fs');
const os = require('os');
const path = require('path');
const { execFile } = require('child_process');

const THERMAL_CUTOFF_C = 95.0;
const PSU_12V_DROP_V = 11.40;

const KNOWN_BUGCHECKS = {
  0x0000000A: 'IRQL_NOT_LESS_OR_EQUAL',
  0x0000001A: 'MEMORY_MANAGEMENT',
  0x0000001E: 'KMODE_EXCEPTION_NOT_HANDLED',
  0x0000003B: 'SYSTEM_SERVICE_EXCEPTION',
  0x00000050: 'PAGE_FAULT_IN_NONPAGED_AREA',
  0x0000007E: 'SYSTEM_THREAD_EXCEPTION_NOT_HANDLED',
  0x0000009F: 'DRIVER_POWER_STATE_FAILURE',
  0x000000D1: 'DRIVER_IRQL_NOT_LESS_OR_EQUAL',
  0x00000101: 'CLOCK_WATCHDOG_TIMEOUT',
  0x00000116: 'VIDEO_TDR_FAILURE',
  0x00000119: 'VIDEO_SCHEDULER_INTERNAL_ERROR',
  0x00000124: 'WHEA_UNCORRECTABLE_ERROR',
  0x00000133: 'DPC_WATCHDOG_VIOLATION',
  0x00000139: 'KERNEL_SECURITY_CHECK_FAILURE'
};

const PRIORITY_DRIVERS = new Set([
  'nvlddmkm.sys', 'amdkmdag.sys', 'atikmpag.sys', 'igdkmd64.sys', 'igdkmdn64.sys',
  'dxgkrnl.sys', 'dxgmms2.sys', 'stornvme.sys', 'iastora.sys', 'vgk.sys'
]);

function execFileAsync(cmd, args, timeout = 4000) {
  return new Promise((resolve) => {
    execFile(cmd, args, { timeout, windowsHide: true, maxBuffer: 1024 * 1024 }, (err, stdout) => {
      if (err) return resolve('');
      resolve(stdout || '');
    });
  });
}

function parseWindowsMinidumpBuffer(buf, filePath, mtimeIso) {
  if (!buf || buf.length < 32) return null;
  let bugCheckCode = 0;
  const sig4 = buf.subarray(0, 4).toString('ascii');
  const sig8 = buf.subarray(0, 8).toString('ascii');

  if (sig8 === 'PAGEDU64' && buf.length >= 0x60) {
    bugCheckCode = buf.readUInt32LE(0x38);
  } else if (sig4 === 'MDMP' && buf.length >= 32) {
    const streamCount = buf.readUInt32LE(0x08);
    const dirRva = buf.readUInt32LE(0x0C);
    for (let i = 0; i < streamCount && dirRva + (i + 1) * 12 <= buf.length; i++) {
      const off = dirRva + i * 12;
      const streamType = buf.readUInt32LE(off);
      const dataSize = buf.readUInt32LE(off + 4);
      const dataRva = buf.readUInt32LE(off + 8);
      if (streamType === 6 && dataSize >= 48 && dataRva + 48 <= buf.length) {
        bugCheckCode = buf.readUInt32LE(dataRva + 8);
      }
    }
  }

  const scan = buf.subarray(0, Math.min(buf.length, 3 * 1024 * 1024));
  const combinedText = scan.toString('latin1') + '\n' + scan.toString('utf16le');
  const matches = combinedText.match(/\b([A-Za-z0-9_\-]{3,40}\.sys)\b/gi) || [];
  const unique = [...new Set(matches)];

  let driver = unique.find((d) => PRIORITY_DRIVERS.has(d.toLowerCase()));
  if (!driver) {
    driver = unique.find((d) => !['ntoskrnl.sys', 'hal.sys', 'win32k.sys'].includes(d.toLowerCase())) || unique[0] || null;
  }

  const bugName = KNOWN_BUGCHECKS[bugCheckCode] || (bugCheckCode ? `BUGCHECK_0x${bugCheckCode.toString(16).toUpperCase()}` : 'UNKNOWN_CRASH_DUMP');
  return {
    filePath,
    timestampUtc: mtimeIso,
    bugCheckCode,
    bugCheckHex: `0x${bugCheckCode.toString(16).toUpperCase().padStart(8, '0')}`,
    bugCheckName: bugName,
    offendingDriver: driver,
    engine: 'Minidump Binary / WinDbg Parser'
  };
}

async function scanWindowsEventsAndDump() {
  const events = [];
  const psQuery = `
    $ids = @(41, 1001, 18, 19)
    $start = (Get-Date).AddDays(-7)
    try {
      Get-WinEvent -FilterHashtable @{ LogName='System'; Id=$ids; StartTime=$start } -MaxEvents 25 -ErrorAction Stop |
      ForEach-Object {
        [PSCustomObject]@{
          eventId = $_.Id
          provider = $_.ProviderName
          timeUtc = $_.TimeCreated.ToUniversalTime().ToString('o')
          level = $_.LevelDisplayName
          message = ($_.Message -replace '\\s+', ' ').Substring(0, [Math]::Min(220, $_.Message.Length))
        }
      } | ConvertTo-Json -Compress
    } catch { '[]' }
  `;

  const out = await execFileAsync('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', psQuery], 5000);
  if (out) {
    try {
      const parsed = JSON.parse(out.trim());
      const arr = Array.isArray(parsed) ? parsed : [parsed];
      for (const item of arr) {
        if (item && item.eventId) events.push(item);
      }
    } catch {}
  }

  let latestDump = null;
  const dumpDir = path.join(process.env.SystemRoot || 'C:\\Windows', 'Minidump');
  if (fs.existsSync(dumpDir)) {
    try {
      const files = fs.readdirSync(dumpDir)
        .filter((f) => f.toLowerCase().endsWith('.dmp'))
        .map((f) => {
          const full = path.join(dumpDir, f);
          const st = fs.statSync(full);
          return { full, mtimeMs: st.mtimeMs, mtimeIso: st.mtime.toISOString() };
        })
        .sort((a, b) => b.mtimeMs - a.mtimeMs);

      if (files.length > 0) {
        const buf = fs.readFileSync(files[0].full);
        latestDump = parseWindowsMinidumpBuffer(buf, files[0].full, files[0].mtimeIso);
      }
    } catch {}
  }

  return { events, latestDump };
}

async function scanMacOsPanicsAndCrashes() {
  const events = [];
  let latestDump = null;
  const dirs = [
    '/Library/Logs/DiagnosticReports',
    path.join(os.homedir(), 'Library', 'Logs', 'DiagnosticReports')
  ];

  const panicFiles = [];
  const sevenDaysAgo = Date.now() - 7 * 24 * 3600 * 1000;

  for (const dir of dirs) {
    if (!fs.existsSync(dir)) continue;
    try {
      for (const name of fs.readdirSync(dir)) {
        if (!/\.(panic|ips)$/i.test(name)) continue;
        if (!/panic|kernel|watchdog|reset|thermal/i.test(name)) continue;
        const full = path.join(dir, name);
        const st = fs.statSync(full);
        if (st.mtimeMs >= sevenDaysAgo) {
          panicFiles.push({ full, name, mtimeMs: st.mtimeMs, mtimeIso: st.mtime.toISOString() });
        }
      }
    } catch {}
  }

  panicFiles.sort((a, b) => b.mtimeMs - a.mtimeMs);

  for (const pf of panicFiles.slice(0, 10)) {
    let text = '';
    try {
      text = fs.readFileSync(pf.full, 'utf8').slice(0, 12000);
    } catch {}

    const isThermal = /thermal|overheat|temperature/i.test(text);
    const isMemory = /memory|ecc|vm_fault|zone_map|bit.?flip|cache/i.test(text);
    const kextMatch = text.match(/((?:com\.[a-zA-Z0-9_.\-]+)|(?:[A-Za-z0-9_\-]+\.kext))/);
    const offendingDriver = kextMatch ? kextMatch[1] : null;
    const mappedEventId = isMemory ? 18 : offendingDriver ? 1001 : 41;

    events.push({
      eventId: mappedEventId,
      provider: 'macOS DiagnosticReports',
      timeUtc: pf.mtimeIso,
      level: 'Critical',
      message: `${pf.name}${isThermal ? ' (Thermal Event)' : ''}${offendingDriver ? ` — ${offendingDriver}` : ''}`
    });

    if (!latestDump) {
      latestDump = {
        filePath: pf.full,
        timestampUtc: pf.mtimeIso,
        bugCheckCode: isMemory ? 0x0000001A : 0x00000116,
        bugCheckHex: isMemory ? '0x0000001A' : '0x00000116',
        bugCheckName: isMemory ? 'MACOS_MEMORY_PANIC' : 'MACOS_KERNEL_PANIC',
        offendingDriver,
        engine: 'macOS Panic / IPS Analyzer'
      };
    }
  }

  return { events, latestDump };
}

/**
 * FR-05: Deterministic Correlation Engine implementing the exact SRS Section 3
 * Diagnostic Heuristics Matrix.
 */
function correlateDiagnostics({ lastSnapshot, events = [], latestDump = null, liveRamBitFlipErrors = 0 }) {
  const analyzedAtUtc = new Date().toISOString();
  const evidence = [];

  const hasEvent41 = events.some((e) => e.eventId === 41);
  const hasEvent1001 = events.some((e) => e.eventId === 1001);
  const hasWhea18Or19 = events.some((e) => e.eventId === 18 || e.eventId === 19);

  const totalBitFlips = Math.max(liveRamBitFlipErrors || 0, (lastSnapshot && lastSnapshot.ramBitFlipErrors) || 0);
  const hasThermalSpike = Boolean(
    lastSnapshot && (lastSnapshot.cpuTempC >= THERMAL_CUTOFF_C || lastSnapshot.gpuTempC >= THERMAL_CUTOFF_C)
  );
  const hasPsuRailDrop = Boolean(
    lastSnapshot && lastSnapshot.rail12VVolts > 0.5 && lastSnapshot.rail12VVolts < PSU_12V_DROP_V
  );
  const hasOffendingDriver = Boolean(latestDump && latestDump.offendingDriver);

  if (lastSnapshot) {
    evidence.push(
      `Blackbox Last Telemetry: CPU ${lastSnapshot.cpuTempC.toFixed(1)}°C, GPU ${lastSnapshot.gpuTempC.toFixed(1)}°C, +12V ${lastSnapshot.rail12VVolts.toFixed(2)}V, VCore ${lastSnapshot.vCoreVolts.toFixed(3)}V, Bit-Flips=${totalBitFlips}`
    );
  } else {
    evidence.push('ยังไม่พบข้อมูล Telemetry ก่อนหน้าในไฟล์ Blackbox CSV');
  }

  for (const ev of events.slice(0, 5)) {
    evidence.push(`OS Event ID ${ev.eventId} (${ev.provider}) — ${ev.message}`);
  }

  if (latestDump) {
    evidence.push(
      `Crash Dump (${path.basename(latestDump.filePath)}): ${latestDump.bugCheckHex} (${latestDump.bugCheckName}), Driver: ${latestDump.offendingDriver || 'Unknown'}`
    );
  }

  // Rule 1: BSOD (Event ID 1001) + Crash Dump identifies offending driver
  if ((hasEvent1001 || (latestDump && latestDump.bugCheckCode !== 0)) && hasOffendingDriver) {
    const drv = latestDump.offendingDriver;
    return {
      analyzedAtUtc,
      category: 'DriverConflictOrCorruption',
      severity: 'critical',
      badge: 'DRIVER CONFLICT / CORRUPTION',
      titleTh: 'Driver Conflict / Corruption — ไดรเวอร์ขัดแย้งหรือเสียหาย',
      summaryTh: `ตรวจพบจอฟ้า BSOD / Kernel Panic (Event ID 1001) ร่วมกับไฟล์ Dump ที่ชี้เป้าไปยังไดรเวอร์ ${drv} (${latestDump.bugCheckHex} — ${latestDump.bugCheckName})`,
      recommendationTh: `ตัวไดรเวอร์ ${drv} ประมวลผลผิดพลาด แนะนำให้ใช้ DDU คลีนไดรเวอร์ (บน Windows) หรืออัปเดต/ถอน Kext ที่มีปัญหา (บน macOS) แล้วติดตั้งเวอร์ชันเสถียรใหม่`,
      lastSnapshot,
      events,
      latestDump,
      evidence
    };
  }

  // Rule 2: Freeze / Memory Exception (Bit-Flip or WHEA ID 18/19)
  if (totalBitFlips > 0 || hasWhea18Or19) {
    return {
      analyzedAtUtc,
      category: 'RamOrMemoryControllerFault',
      severity: 'critical',
      badge: 'RAM / MEMORY CONTROLLER FAULT',
      titleTh: 'RAM / Memory Controller Fault — ความผิดปกติของแรมหรือคอนโทรลเลอร์',
      summaryTh: totalBitFlips > 0
        ? `ตรวจพบข้อผิดพลาดบิตพลิก (Bit-Flip) ใน RAM Worker Buffer จำนวน ${totalBitFlips} ครั้ง${hasWhea18Or19 ? ' ร่วมกับ WHEA Event ID 18/19' : ''}`
        : 'ตรวจพบ WHEA Hardware Error (Event ID 18/19) จาก Memory Controller หรือ CPU Cache',
      recommendationTh: 'มีอาการบิตพลิก (Bit-Flip) ตรวจสอบความเข้ากันได้ของโปรไฟล์ XMP/EXPO ลดความเร็วบัสแรมกลับเป็นค่ามาตรฐาน และทดสอบสลับแถวแรมทีละแถว',
      lastSnapshot,
      events,
      latestDump,
      evidence
    };
  }

  // Rule 3: Event ID 41 + Thermal Cutoff >= 95.0°C
  if (hasEvent41 && hasThermalSpike) {
    const hot = lastSnapshot.cpuTempC >= lastSnapshot.gpuTempC
      ? `CPU สูงถึง ${lastSnapshot.cpuTempC.toFixed(1)}°C`
      : `GPU สูงถึง ${lastSnapshot.gpuTempC.toFixed(1)}°C`;
    return {
      analyzedAtUtc,
      category: 'ThermalProtectionTriggered',
      severity: 'critical',
      badge: 'THERMAL PROTECTION TRIGGERED',
      titleTh: 'Thermal Protection Triggered — ระบบตัดไฟฉุกเฉินจากความร้อนสูง',
      summaryTh: `เครื่องดับวูบทันที (Event ID 41) โดยข้อมูล Blackbox วินาทีสุดท้ายพบอุณหภูมิ ${hot} (เกินเกณฑ์วิกฤต ≥ 95.0°C)`,
      recommendationTh: 'ระบบตัดไฟฉุกเฉิน ให้ตรวจสอบซิลิโคนระบายความร้อน การหมุนของพัดลม การอุดตันของฝุ่น หรือการทำงานของปั๊มน้ำระบายความร้อน',
      lastSnapshot,
      events,
      latestDump,
      evidence
    };
  }

  // Rule 4: Event ID 41 + Normal Temp + 12V Rail < 11.40V
  if (hasEvent41 && !hasThermalSpike && hasPsuRailDrop) {
    return {
      analyzedAtUtc,
      category: 'PowerSupplyFailure',
      severity: 'critical',
      badge: 'POWER SUPPLY FAILURE',
      titleTh: 'Power Supply Failure / Transient Drop — แรงดันไฟราง +12V ตกต่ำ',
      summaryTh: `เครื่องดับวูบทันที (Event ID 41) แม้อุณหภูมิปกติ (CPU ${lastSnapshot.cpuTempC.toFixed(1)}°C / GPU ${lastSnapshot.gpuTempC.toFixed(1)}°C) แต่ราง +12V ตกต่ำเหลือ ${lastSnapshot.rail12VVolts.toFixed(2)}V (< 11.40V)`,
      recommendationTh: 'PSU จ่ายกระแสไม่ไหวเมื่อมีการดึงโหลดสูง (Transient Drop) หรือสายไฟหลวม แนะนำตรวจสอบขั้วต่อสายไฟและทดสอบเปลี่ยน PSU ที่มีกำลังวัตต์เพียงพอ',
      lastSnapshot,
      events,
      latestDump,
      evidence
    };
  }

  if (hasEvent41 || hasEvent1001) {
    return {
      analyzedAtUtc,
      category: 'UnknownUnexpectedShutdown',
      severity: 'warning',
      badge: 'UNEXPECTED SHUTDOWN',
      titleTh: 'Unexpected Shutdown — พบประวัติการดับผิดปกติ',
      summaryTh: 'ตรวจพบประวัติเครื่องดับหรือรีสตาร์ทผิดปกติ แต่ยังไม่พบค่าเซนเซอร์เกินเกณฑ์วิกฤตในวินาทีสุดท้าย',
      recommendationTh: 'แนะนำให้เปิด Stress Test พร้อมระบบบันทึก Blackbox เพื่อจำลองภาระงานและดักจับหลักฐานความผิดปกติในรอบถัดไป',
      lastSnapshot,
      events,
      latestDump,
      evidence
    };
  }

  return {
    analyzedAtUtc,
    category: 'Healthy',
    severity: 'normal',
    badge: 'SYSTEM STABLE',
    titleTh: 'System Stable — ไม่พบความผิดปกติหรือประวัติเครื่องดับวิกฤต',
    summaryTh: 'ไม่พบเหตุการณ์เครื่องดับกะทันหัน (Event ID 41), จอฟ้า BSOD / Panic (1001), WHEA (18/19) หรืออาการ RAM Bit-Flip ในรอบ 7 วันที่ผ่านมา',
    recommendationTh: 'ระบบฮาร์ดแวร์ทำงานเสถียร สามารถสั่งรัน Stress Test จากหน้า Dashboard เพื่อทดสอบความทนทานภายใต้ภาระงานสูงสุดได้ทันที',
    lastSnapshot,
    events,
    latestDump,
    evidence
  };
}

async function getSystemReadiness() {
  if (process.platform === 'win32') {
    const out = await execFileAsync('powershell.exe', [
      '-NoProfile', '-NonInteractive', '-Command',
      `$k = Get-ItemProperty 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\CrashControl' -ErrorAction SilentlyContinue; @{ dump=$k.CrashDumpEnabled; autoReboot=$k.AutoReboot; admin=([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) } | ConvertTo-Json -Compress`
    ], 2500);
    try {
      const d = JSON.parse(out.trim());
      return {
        platform: 'Windows',
        isAdmin: Boolean(d.admin),
        crashDumpLabel: d.dump === 3 ? 'Small Memory Dump (3) ✓' : `Mode ${d.dump ?? 'Unknown'}`,
        autoRebootLabel: d.autoReboot === 0 ? 'Disabled (Commit-Safe) ✓' : 'Enabled (Auto-reboot)',
        isCompliant: d.dump === 3 && d.autoReboot === 0
      };
    } catch {}
  }

  return {
    platform: process.platform === 'darwin' ? 'macOS (Apple Silicon / Intel)' : process.platform,
    isAdmin: typeof process.getuid === 'function' ? process.getuid() === 0 : false,
    crashDumpLabel: process.platform === 'darwin' ? 'DiagnosticReports (.panic / .ips) ✓' : 'System Dump',
    autoRebootLabel: process.platform === 'darwin' ? 'Kernel Panic Persistence Active ✓' : 'Standard',
    isCompliant: true
  };
}

async function applyWindowsCrashControl() {
  if (process.platform !== 'win32') {
    return { ok: true, message: 'macOS เปิดบันทึก Kernel Panic (.panic/.ips) ใน DiagnosticReports ให้อัตโนมัติอยู่แล้ว' };
  }
  const ps = `
    Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\CrashControl' -Name 'CrashDumpEnabled' -Value 3 -Type DWord
    Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\CrashControl' -Name 'AutoReboot' -Value 0 -Type DWord
    Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\CrashControl' -Name 'MinidumpDir' -Value '%SystemRoot%\\Minidump' -Type ExpandString
    Write-Output 'OK'
  `;
  const out = await execFileAsync('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', ps], 3000);
  if (out.includes('OK')) {
    return { ok: true, message: 'ตั้งค่า Registry CrashControl สำเร็จ (Minidump + ปิดรีบูตอัตโนมัติ)' };
  }
  return { ok: false, message: 'ต้องรันโปรแกรมด้วยสิทธิ์ Administrator เพื่อบันทึก Registry CrashControl' };
}

async function runFullPostMortem(blackboxLogger, liveRamBitFlipErrors = 0) {
  const scanned = process.platform === 'win32'
    ? await scanWindowsEventsAndDump()
    : await scanMacOsPanicsAndCrashes();

  const cutoff = scanned.events.length > 0
    ? scanned.events[0].timeUtc
    : (scanned.latestDump ? scanned.latestDump.timestampUtc : null);

  const lastSnapshot = blackboxLogger.readLastSnapshotBefore(cutoff);
  return correlateDiagnostics({
    lastSnapshot,
    events: scanned.events,
    latestDump: scanned.latestDump,
    liveRamBitFlipErrors
  });
}

module.exports = {
  THERMAL_CUTOFF_C,
  PSU_12V_DROP_V,
  parseWindowsMinidumpBuffer,
  correlateDiagnostics,
  runFullPostMortem,
  getSystemReadiness,
  applyWindowsCrashControl
};
