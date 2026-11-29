'use strict';

const path = require('path');
const fs = require('fs');
const { app, BrowserWindow, ipcMain, shell, dialog } = require('electron');
const { FlushSafeBlackboxLogger } = require('./core/blackboxLogger');
const { CrossPlatformTelemetryProvider } = require('./core/telemetryProvider');
const { StressManager } = require('./core/stressManager');
const {
  runFullPostMortem,
  getSystemReadiness,
  applyWindowsCrashControl
} = require('./core/postMortemAnalyzer');

let mainWindow = null;
let telemetryTimer = null;
let blackboxLogger = null;
let telemetryProvider = null;
let stressManager = null;

let lastCpuUsage = process.cpuUsage();
let lastHrTime = process.hrtime.bigint();

function sampleAppOverhead() {
  const curCpu = process.cpuUsage(lastCpuUsage);
  const curHr = process.hrtime.bigint();
  const elapsedUs = Math.max(1, Number(curHr - lastHrTime) / 1000);
  lastCpuUsage = process.cpuUsage();
  lastHrTime = curHr;

  const cpuPct = Math.min(100, ((curCpu.user + curCpu.system) / elapsedUs) * 100);
  const memMb = process.memoryUsage().rss / (1024 * 1024);
  return { cpuPercent: +cpuPct.toFixed(2), ramMb: +memMb.toFixed(1) };
}

function createWindow() {
  const isMac = process.platform === 'darwin';
  mainWindow = new BrowserWindow({
    width: 1260,
    height: 830,
    minWidth: 1020,
    minHeight: 680,
    title: 'BlackboxDiag — Hardware Diagnostics & Blackbox Telemetry',
    backgroundColor: '#f5f7fa',
    titleBarStyle: isMac ? 'hiddenInset' : 'default',
    trafficLightPosition: isMac ? { x: 16, y: 16 } : undefined,
    webPreferences: {
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: false
    }
  });

  mainWindow.loadFile(path.join(__dirname, 'renderer', 'index.html'));
  mainWindow.on('closed', () => { mainWindow = null; });
}

function startTelemetryLoop() {
  const logDir = path.join(app.getPath('userData'), 'BlackboxLogs');
  blackboxLogger = new FlushSafeBlackboxLogger(logDir);
  telemetryProvider = new CrossPlatformTelemetryProvider();
  stressManager = new StressManager();

  const tick = () => {
    const activeStress = stressManager.getActiveModulesSummary();
    const ramErrors = stressManager.getTotalRamBitFlipErrors();
    const snapshot = telemetryProvider.captureSnapshot({
      ramBitFlipErrors: ramErrors,
      activeStressModules: activeStress,
      gpuStressActive: stressManager.isGpuRunning()
    });

    // FR-02: Unbuffered WriteThrough + fsyncSync every 1,000 ms
    blackboxLogger.appendAndFlush(snapshot);

    if (mainWindow && !mainWindow.isDestroyed()) {
      mainWindow.webContents.send('telemetry:tick', {
        snapshot,
        blackbox: blackboxLogger.getStatus(),
        stress: stressManager.getMetrics(),
        overhead: sampleAppOverhead()
      });
    }
  };

  tick();
  telemetryTimer = setInterval(tick, 1000);
}

function registerIpc() {
  ipcMain.handle('blackbox:history', () => {
    return {
      rows: blackboxLogger ? blackboxLogger.readRecentSnapshots(60) : [],
      status: blackboxLogger ? blackboxLogger.getStatus() : null
    };
  });

  ipcMain.handle('stress:toggle', async (_evt, moduleName) => {
    if (!stressManager) return null;
    await stressManager.toggleModule(moduleName);
    return stressManager.getMetrics();
  });

  ipcMain.handle('stress:toggleAll', async () => {
    if (!stressManager) return null;
    const metrics = stressManager.getMetrics();
    if (metrics.isAnyRunning) await stressManager.stopAll();
    else stressManager.startAll();
    return stressManager.getMetrics();
  });

  ipcMain.on('stress:gpuReport', (_evt, data) => {
    if (stressManager && data) stressManager.updateGpuTelemetry(data);
  });

  ipcMain.handle('postmortem:scan', async () => {
    if (!blackboxLogger) return null;
    return runFullPostMortem(blackboxLogger, stressManager ? stressManager.getTotalRamBitFlipErrors() : 0);
  });

  ipcMain.handle('system:readiness', async () => getSystemReadiness());
  ipcMain.handle('system:applyCrashControl', async () => applyWindowsCrashControl());

  ipcMain.handle('blackbox:openFolder', async () => {
    if (blackboxLogger) await shell.openPath(blackboxLogger.logDirectory);
    return true;
  });

  ipcMain.handle('report:export', async (_evt, payload) => {
    const { canceled, filePath } = await dialog.showSaveDialog(mainWindow, {
      title: 'ส่งออกรายงานวินิจฉัย BlackboxDiag',
      defaultPath: path.join(app.getPath('desktop'), `BlackboxDiag_Report_${Date.now()}.json`),
      filters: [{ name: 'JSON Report', extensions: ['json'] }]
    });
    if (canceled || !filePath) return { saved: false };
    fs.writeFileSync(filePath, JSON.stringify(payload, null, 2), 'utf8');
    return { saved: true, filePath };
  });
}

app.whenReady().then(() => {
  registerIpc();
  createWindow();
  startTelemetryLoop();

  app.on('activate', () => {
    if (BrowserWindow.getAllWindows().length === 0) createWindow();
  });
});

app.on('before-quit', async () => {
  if (telemetryTimer) clearInterval(telemetryTimer);
  if (stressManager) await stressManager.stopAll();
  if (blackboxLogger) blackboxLogger.close();
});

app.on('window-all-closed', () => {
  if (process.platform !== 'darwin') app.quit();
});
