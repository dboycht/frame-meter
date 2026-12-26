const { contextBridge, ipcRenderer } = require('electron');

contextBridge.exposeInMainWorld('overlay', {
  onPresentation: (callback) => ipcRenderer.on('presentation', (_event, value) => callback(value)),
  onTelemetry: (callback) => ipcRenderer.on('telemetry', (_event, value) => callback(value)),
  ready: () => ipcRenderer.send('overlay-ready'),
  resize: (height) => ipcRenderer.send('overlay-height', height),
});
