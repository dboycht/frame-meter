const { contextBridge, ipcRenderer } = require('electron');

contextBridge.exposeInMainWorld('settings', {
  state: () => ipcRenderer.invoke('settings-state'),
  preview: (config) => ipcRenderer.invoke('preview', config),
  save: () => ipcRenderer.invoke('save'),
  cancel: () => ipcRenderer.send('cancel'),
  reposition: () => ipcRenderer.send('reposition'),
  choosePresentMon: () => ipcRenderer.invoke('choose-presentmon'),
  onTelemetry: (callback) => ipcRenderer.on('telemetry', (_event, value) => callback(value)),
});
