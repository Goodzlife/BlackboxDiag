'use strict';

const { contextBridge, ipcRenderer } = require('electron');

contextBridge.exposeInMainWorld('blackboxApi', {
  platform: process.platform,
  arch: process.arch,
  onTelemetryTick: (callback) => {
    const listener = (_evt, payload) => callback(payload);
    ipcRenderer.on('telemetry:tick', listener);
    return () => ipcRenderer.removeListener('telemetry:tick', listener);
  },
  getHistory: () => ipcRenderer.invoke('blackbox:history'),
  toggleStress: (moduleName) => ipcRenderer.invoke('stress:toggle', moduleName),
  toggleAllStress: () => ipcRenderer.invoke('stress:toggleAll'),
  reportGpuMetrics: (data) => ipcRenderer.send('stress:gpuReport', data),
  scanPostMortem: () => ipcRenderer.invoke('postmortem:scan'),
  getSystemReadiness: () => ipcRenderer.invoke('system:readiness'),
  applyCrashControl: () => ipcRenderer.invoke('system:applyCrashControl'),
  openBlackboxFolder: () => ipcRenderer.invoke('blackbox:openFolder'),
  exportReport: (payload) => ipcRenderer.invoke('report:export', payload)
});
