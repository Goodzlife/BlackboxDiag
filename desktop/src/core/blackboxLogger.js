'use strict';

const fs = require('fs');
const path = require('path');

const CSV_HEADER =
  'TimestampUtc,CpuTempC,GpuTempC,CpuLoadPct,GpuLoadPct,VCoreV,Rail12VV,Rail5VV,Rail33VV,CpuFanRpm,GpuFanRpm,MemUsedGb,MemTotalGb,MemUsagePct,RamBitFlipErrors,ActiveStress';

const DEFAULT_MAX_FILE_BYTES = 50 * 1024 * 1024; // 50 MB (FR-02)
const DEFAULT_MAX_ARCHIVES = 3;

/**
 * FR-02: Flush-Safe Rolling CSV Blackbox Logger.
 * Opens file with O_SYNC (WriteThrough) and invokes fs.fsyncSync() every 1,000 ms
 * to guarantee telemetry data survives sudden power cutoff.
 */
class FlushSafeBlackboxLogger {
  constructor(logDirectory, maxFileBytes = DEFAULT_MAX_FILE_BYTES, maxArchives = DEFAULT_MAX_ARCHIVES) {
    this.logDirectory = logDirectory;
    this.maxFileBytes = Math.max(4096, maxFileBytes);
    this.maxArchives = Math.max(1, maxArchives);
    this.activeFilePath = path.join(this.logDirectory, 'telemetry_blackbox.csv');
    this.fd = null;
    this.currentFileSizeBytes = 0;
    this.totalLinesWritten = 0;
    this.lastFlushUtc = null;

    fs.mkdirSync(this.logDirectory, { recursive: true });
    this._openStream();
  }

  _openStream() {
    const flags =
      fs.constants.O_WRONLY |
      fs.constants.O_CREAT |
      fs.constants.O_APPEND |
      (fs.constants.O_SYNC || 0);

    const existed = fs.existsSync(this.activeFilePath);
    this.fd = fs.openSync(this.activeFilePath, flags, 0o644);
    const stat = fs.fstatSync(this.fd);
    this.currentFileSizeBytes = stat.size;

    if (!existed || this.currentFileSizeBytes === 0) {
      const headerBuf = Buffer.from(CSV_HEADER + '\r\n', 'utf8');
      fs.writeSync(this.fd, headerBuf);
      fs.fsyncSync(this.fd);
      this.currentFileSizeBytes = headerBuf.length;
    }
  }

  _archivePath(index) {
    return path.join(this.logDirectory, `telemetry_blackbox.${index}.csv`);
  }

  _rollOver() {
    if (this.fd !== null) {
      try { fs.fsyncSync(this.fd); } catch {}
      try { fs.closeSync(this.fd); } catch {}
      this.fd = null;
    }

    for (let i = this.maxArchives; i >= 1; i--) {
      const target = this._archivePath(i);
      if (i === this.maxArchives && fs.existsSync(target)) {
        fs.unlinkSync(target);
      }
      const src = i === 1 ? this.activeFilePath : this._archivePath(i - 1);
      if (fs.existsSync(src)) {
        fs.renameSync(src, target);
      }
    }

    this._openStream();
  }

  static formatCsvLine(s) {
    const stress = String(s.activeStressModules || 'None').replace(/[,\r\n]/g, ';');
    return [
      s.timestampUtc,
      s.cpuTempC.toFixed(1),
      s.gpuTempC.toFixed(1),
      s.cpuLoadPercent.toFixed(1),
      s.gpuLoadPercent.toFixed(1),
      s.vCoreVolts.toFixed(3),
      s.rail12VVolts.toFixed(3),
      s.rail5VVolts.toFixed(3),
      s.rail33VVolts.toFixed(3),
      Math.round(s.cpuFanRpm),
      Math.round(s.gpuFanRpm),
      s.memoryUsedGb.toFixed(2),
      s.memoryTotalGb.toFixed(2),
      s.memoryUsagePercent.toFixed(1),
      Math.round(s.ramBitFlipErrors || 0),
      stress
    ].join(',');
  }

  static parseCsvLine(line) {
    if (!line || line.startsWith('TimestampUtc')) return null;
    const p = line.trim().split(',');
    if (p.length < 15) return null;
    const cpuTempC = parseFloat(p[1]);
    if (Number.isNaN(cpuTempC)) return null;

    return {
      timestampUtc: p[0],
      cpuTempC,
      gpuTempC: parseFloat(p[2]) || 0,
      cpuLoadPercent: parseFloat(p[3]) || 0,
      gpuLoadPercent: parseFloat(p[4]) || 0,
      vCoreVolts: parseFloat(p[5]) || 0,
      rail12VVolts: parseFloat(p[6]) || 0,
      rail5VVolts: parseFloat(p[7]) || 0,
      rail33VVolts: parseFloat(p[8]) || 0,
      cpuFanRpm: parseInt(p[9], 10) || 0,
      gpuFanRpm: parseInt(p[10], 10) || 0,
      memoryUsedGb: parseFloat(p[11]) || 0,
      memoryTotalGb: parseFloat(p[12]) || 0,
      memoryUsagePercent: parseFloat(p[13]) || 0,
      ramBitFlipErrors: parseInt(p[14], 10) || 0,
      activeStressModules: p[15] || 'None'
    };
  }

  appendAndFlush(snapshot) {
    if (this.fd === null) this._openStream();

    const lineBuf = Buffer.from(FlushSafeBlackboxLogger.formatCsvLine(snapshot) + '\r\n', 'utf8');
    if (this.currentFileSizeBytes + lineBuf.length > this.maxFileBytes) {
      this._rollOver();
    }

    fs.writeSync(this.fd, lineBuf);
    // Guarantee commit to physical media even on sudden power loss
    fs.fsyncSync(this.fd);

    this.currentFileSizeBytes += lineBuf.length;
    this.totalLinesWritten += 1;
    this.lastFlushUtc = new Date().toISOString();
  }

  getStatus() {
    return {
      logDirectory: this.logDirectory,
      activeFilePath: this.activeFilePath,
      currentFileSizeBytes: this.currentFileSizeBytes,
      maxFileSizeBytes: this.maxFileBytes,
      totalLinesWritten: this.totalLinesWritten,
      lastFlushUtc: this.lastFlushUtc
    };
  }

  readRecentSnapshots(maxCount = 60) {
    const files = [];
    if (fs.existsSync(this.activeFilePath)) files.push(this.activeFilePath);
    for (let i = 1; i <= this.maxArchives; i++) {
      const p = this._archivePath(i);
      if (fs.existsSync(p)) files.push(p);
    }

    const collected = [];
    for (const file of files) {
      if (collected.length >= maxCount) break;
      const tail = this._readTailLines(file, maxCount - collected.length + 10);
      for (let i = tail.length - 1; i >= 0 && collected.length < maxCount; i--) {
        const parsed = FlushSafeBlackboxLogger.parseCsvLine(tail[i]);
        if (parsed) collected.push(parsed);
      }
    }
    return collected.reverse();
  }

  readLastSnapshotBefore(cutoffIso = null) {
    const recent = this.readRecentSnapshots(200);
    if (recent.length === 0) return null;
    if (!cutoffIso) return recent[recent.length - 1];

    const cutoffMs = Date.parse(cutoffIso);
    for (let i = recent.length - 1; i >= 0; i--) {
      if (Date.parse(recent[i].timestampUtc) <= cutoffMs) {
        return recent[i];
      }
    }
    return recent[recent.length - 1];
  }

  _readTailLines(filePath, maxLines) {
    try {
      const stat = fs.statSync(filePath);
      if (stat.size === 0) return [];
      const readSize = Math.min(stat.size, 256 * 1024);
      const start = stat.size - readSize;
      const fd = fs.openSync(filePath, 'r');
      try {
        const buf = Buffer.alloc(readSize);
        fs.readSync(fd, buf, 0, readSize, start);
        const lines = buf.toString('utf8').split(/\r?\n/).filter(Boolean);
        if (start > 0 && lines.length > 0) lines.shift(); // drop partial line
        return lines.slice(-maxLines);
      } finally {
        fs.closeSync(fd);
      }
    } catch {
      return [];
    }
  }

  close() {
    if (this.fd !== null) {
      try { fs.fsyncSync(this.fd); } catch {}
      try { fs.closeSync(this.fd); } catch {}
      this.fd = null;
    }
  }
}

module.exports = { FlushSafeBlackboxLogger, CSV_HEADER };
