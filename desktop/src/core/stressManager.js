'use strict';

const os = require('os');
const path = require('path');
const { Worker } = require('worker_threads');

class StressManager {
  constructor() {
    this.modules = {
      cpu: { running: false, workers: [], startMs: 0, totalFlops: 0, errors: 0 },
      ram: { running: false, workers: [], startMs: 0, totalBytes: 0, passes: 0, errors: 0 },
      gpu: { running: false, startMs: 0, dispatchesPerSec: 0, errors: 0, rendererInfo: 'WebGL2 / Compute' },
      storage: { running: false, workers: [], startMs: 0, totalBytes: 0, errors: 0 }
    };
  }

  getActiveModulesSummary() {
    const active = [];
    if (this.modules.cpu.running) active.push('CPU');
    if (this.modules.ram.running) active.push('RAM');
    if (this.modules.gpu.running) active.push('GPU');
    if (this.modules.storage.running) active.push('STORAGE');
    return active.length ? active.join('+') : 'None';
  }

  getTotalRamBitFlipErrors() {
    return this.modules.ram.errors;
  }

  isGpuRunning() {
    return this.modules.gpu.running;
  }

  updateGpuTelemetry({ dispatchesPerSec = 0, errors = 0, rendererInfo }) {
    this.modules.gpu.dispatchesPerSec = dispatchesPerSec;
    this.modules.gpu.errors = errors;
    if (rendererInfo) this.modules.gpu.rendererInfo = rendererInfo;
  }

  startModule(name) {
    const mod = this.modules[name];
    if (!mod || mod.running) return;

    mod.running = true;
    mod.startMs = Date.now();
    mod.errors = 0;

    if (name === 'cpu') {
      mod.totalFlops = 0;
      const count = Math.max(1, os.cpus().length);
      const workerPath = path.join(__dirname, 'workers', 'cpuWorker.js');
      for (let i = 0; i < count; i++) {
        const w = new Worker(workerPath, { workerData: { workerId: i } });
        w.on('message', (m) => { mod.totalFlops += m.flops || 0; });
        w.on('error', () => {});
        mod.workers.push(w);
      }
    } else if (name === 'ram') {
      mod.totalBytes = 0;
      mod.passes = 0;
      const count = Math.min(4, Math.max(1, Math.floor(os.cpus().length / 2)));
      const workerPath = path.join(__dirname, 'workers', 'ramWorker.js');
      for (let i = 0; i < count; i++) {
        const w = new Worker(workerPath, { workerData: { sizeMb: 64 } });
        w.on('message', (m) => {
          mod.totalBytes += m.bytesVerified || 0;
          mod.passes += m.passes || 0;
          mod.errors += m.errors || 0;
        });
        w.on('error', () => {});
        mod.workers.push(w);
      }
    } else if (name === 'storage') {
      mod.totalBytes = 0;
      const count = 4;
      const workDir = path.join(os.tmpdir(), 'BlackboxDiag_IoBurst');
      const workerPath = path.join(__dirname, 'workers', 'storageWorker.js');
      for (let i = 0; i < count; i++) {
        const w = new Worker(workerPath, { workerData: { workDir, workerId: i, blocksPerPass: 16 } });
        w.on('message', (m) => {
          mod.totalBytes += m.bytesTransferred || 0;
          mod.errors += m.errors || 0;
        });
        w.on('error', () => { mod.errors++; });
        mod.workers.push(w);
      }
    }
  }

  async stopModule(name) {
    const mod = this.modules[name];
    if (!mod || !mod.running) return;
    mod.running = false;

    if (mod.workers && mod.workers.length) {
      const workers = mod.workers.splice(0);
      await Promise.all(
        workers.map(
          (w) =>
            new Promise((resolve) => {
              const t = setTimeout(() => {
                w.terminate().finally(resolve);
              }, 800);
              w.once('exit', () => {
                clearTimeout(t);
                resolve();
              });
              try { w.postMessage('stop'); } catch { w.terminate().finally(resolve); }
            })
        )
      );
    }
  }

  async toggleModule(name) {
    if (!this.modules[name]) return;
    if (this.modules[name].running) await this.stopModule(name);
    else this.startModule(name);
  }

  startAll() {
    for (const k of ['cpu', 'ram', 'gpu', 'storage']) this.startModule(k);
  }

  async stopAll() {
    await Promise.all(['cpu', 'ram', 'gpu', 'storage'].map((k) => this.stopModule(k)));
  }

  getMetrics() {
    const now = Date.now();
    const cpuSec = Math.max(0.2, (now - this.modules.cpu.startMs) / 1000);
    const ramSec = Math.max(0.2, (now - this.modules.ram.startMs) / 1000);
    const ioSec = Math.max(0.2, (now - this.modules.storage.startMs) / 1000);

    return {
      isAnyRunning: Object.values(this.modules).some((m) => m.running),
      cpu: {
        running: this.modules.cpu.running,
        value: this.modules.cpu.running ? +(this.modules.cpu.totalFlops / (cpuSec * 1e9)).toFixed(2) : 0,
        unit: 'GFLOPS',
        threads: os.cpus().length,
        errors: 0
      },
      ram: {
        running: this.modules.ram.running,
        value: this.modules.ram.running ? +(this.modules.ram.totalBytes / (ramSec * (1024 ** 3))).toFixed(2) : 0,
        unit: 'GB/s',
        passes: this.modules.ram.passes,
        errors: this.modules.ram.errors
      },
      gpu: {
        running: this.modules.gpu.running,
        value: this.modules.gpu.running ? +this.modules.gpu.dispatchesPerSec.toFixed(1) : 0,
        unit: 'disp/s',
        rendererInfo: this.modules.gpu.rendererInfo,
        errors: this.modules.gpu.errors
      },
      storage: {
        running: this.modules.storage.running,
        value: this.modules.storage.running ? +(this.modules.storage.totalBytes / (ioSec * 1024 * 1024)).toFixed(1) : 0,
        unit: 'MB/s',
        errors: this.modules.storage.errors
      }
    };
  }
}

module.exports = { StressManager };
