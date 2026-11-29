'use strict';

const assert = require('assert');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { FlushSafeBlackboxLogger } = require('../src/core/blackboxLogger');
const { correlateDiagnostics, parseWindowsMinidumpBuffer } = require('../src/core/postMortemAnalyzer');

console.log('Running BlackboxDiag Cross-Platform Core Tests...');

// 1. Flush-Safe Blackbox Rolling CSV Test (FR-02)
const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), 'bb_diag_test_'));
try {
  const logger = new FlushSafeBlackboxLogger(tmpDir, 4096, 2);
  for (let i = 0; i < 65; i++) {
    logger.appendAndFlush({
      timestampUtc: new Date(Date.now() - (65 - i) * 1000).toISOString(),
      cpuTempC: 52 + (i % 25),
      gpuTempC: 48,
      cpuLoadPercent: 60,
      gpuLoadPercent: 40,
      vCoreVolts: 1.25,
      rail12VVolts: 12.02,
      rail5VVolts: 5.01,
      rail33VVolts: 3.31,
      cpuFanRpm: 1500,
      gpuFanRpm: 1400,
      memoryUsedGb: 12.5,
      memoryTotalGb: 32.0,
      memoryUsagePercent: 39.1,
      ramBitFlipErrors: 0,
      activeStressModules: 'CPU'
    });
  }
  assert(fs.existsSync(path.join(tmpDir, 'telemetry_blackbox.csv')), 'Active CSV must exist');
  assert(fs.existsSync(path.join(tmpDir, 'telemetry_blackbox.1.csv')), 'Rolled archive .1.csv must exist');
  assert(logger.currentFileSizeBytes <= 4096, 'Active CSV must honor rolling cap');
  const recent = logger.readRecentSnapshots(15);
  assert.strictEqual(recent.length, 15, 'Should read 15 recent snapshots across archives');
  logger.close();
  console.log('  PASS [FR-02] Flush-Safe Rolling CSV + fsync');
} finally {
  fs.rmSync(tmpDir, { recursive: true, force: true });
}

// 2. Minidump Binary Parser Test (FR-04)
{
  const fakeDump = Buffer.alloc(256);
  fakeDump.write('PAGEDU64', 0, 'ascii');
  fakeDump.writeUInt32LE(0x00000116, 0x38); // VIDEO_TDR_FAILURE
  fakeDump.write('...nvlddmkm.sys...', 0x80, 'ascii');
  const parsed = parseWindowsMinidumpBuffer(fakeDump, 'C:\\Windows\\Minidump\\test.dmp', new Date().toISOString());
  assert.strictEqual(parsed.bugCheckCode, 0x116);
  assert.strictEqual(parsed.bugCheckName, 'VIDEO_TDR_FAILURE');
  assert.strictEqual(parsed.offendingDriver, 'nvlddmkm.sys');
  console.log('  PASS [FR-04] Minidump PAGEDU64 & Driver Parser');
}

// 3. Diagnostic Heuristics Matrix Tests (FR-05 — All 4 Failure Cases + Healthy)
const baseSnap = {
  timestampUtc: new Date().toISOString(),
  cpuTempC: 55, gpuTempC: 52, cpuLoadPercent: 75, gpuLoadPercent: 70,
  vCoreVolts: 1.25, rail12VVolts: 12.02, rail5VVolts: 5.01, rail33VVolts: 3.31,
  cpuFanRpm: 1600, gpuFanRpm: 1600, memoryUsedGb: 14, memoryTotalGb: 32,
  memoryUsagePercent: 43.7, ramBitFlipErrors: 0, activeStressModules: 'CPU+GPU'
};

// Case 1: Thermal Shutdown
{
  const r = correlateDiagnostics({
    lastSnapshot: { ...baseSnap, cpuTempC: 97.6 },
    events: [{ eventId: 41, provider: 'Kernel-Power', message: 'Power loss' }]
  });
  assert.strictEqual(r.category, 'ThermalProtectionTriggered');
}

// Case 2: PSU +12V Rail Drop
{
  const r = correlateDiagnostics({
    lastSnapshot: { ...baseSnap, cpuTempC: 66, rail12VVolts: 11.15 },
    events: [{ eventId: 41, provider: 'Kernel-Power', message: 'Power loss' }]
  });
  assert.strictEqual(r.category, 'PowerSupplyFailure');
}

// Case 3: RAM Bit-Flip / WHEA 18
{
  const r = correlateDiagnostics({
    lastSnapshot: { ...baseSnap, ramBitFlipErrors: 2 },
    events: [{ eventId: 18, provider: 'WHEA-Logger', message: 'Machine Check Exception' }]
  });
  assert.strictEqual(r.category, 'RamOrMemoryControllerFault');
}

// Case 4: BSOD Driver Conflict
{
  const r = correlateDiagnostics({
    lastSnapshot: baseSnap,
    events: [{ eventId: 1001, provider: 'BugCheck', message: 'BSOD' }],
    latestDump: { filePath: 'crash.dmp', bugCheckCode: 0x116, bugCheckHex: '0x00000116', bugCheckName: 'VIDEO_TDR_FAILURE', offendingDriver: 'nvlddmkm.sys' }
  });
  assert.strictEqual(r.category, 'DriverConflictOrCorruption');
}

// Case 5: Healthy
{
  const r = correlateDiagnostics({ lastSnapshot: baseSnap, events: [] });
  assert.strictEqual(r.category, 'Healthy');
}
console.log('  PASS [FR-05] Diagnostic Heuristics Matrix (All 5 States)');
console.log('All tests passed!');
