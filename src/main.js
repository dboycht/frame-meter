const { app, BrowserWindow, Menu, Tray, dialog, ipcMain, nativeImage, screen } = require('electron');
const fs = require('node:fs');
const path = require('node:path');
const { defaults, normalize } = require('./model');
const { systemSampler, FpsCapture } = require('./telemetry');

const windows = process.platform === 'win32';
app.setName('Frame Meter');
app.setPath('userData', path.join(app.getPath('appData'), 'Frame Meter'));
if (windows) app.setAppUserModelId('com.frame-meter.desktop');

const smoke = process.argv.includes('--smoke-test');
const configPath = path.join(app.getPath('userData'), 'settings.json');
const capture = new FpsCapture();
const sampleSystem = systemSampler();
let config = normalize();
let draft;
let overlay;
let settings;
let tray;
let ticker;
let telemetry = { cpu: null, memory: null, fps: null, status: '' };

function executable() {
  const candidates = [
    config.presentMon,
    path.join(path.dirname(process.execPath), 'PresentMon.exe'),
    path.join(app.getAppPath(), 'PresentMon.exe'),
  ];
  return candidates.find((candidate) => candidate && fs.existsSync(candidate));
}

function send(win, channel, data) {
  if (win && !win.isDestroyed()) win.webContents.send(channel, data);
}

function tick() {
  telemetry = { ...sampleSystem(), ...capture.read() };
  send(overlay, 'telemetry', telemetry);
  send(settings, 'telemetry', telemetry);
}

function refresh(previous) {
  if (!previous || previous.presentMon !== config.presentMon || previous.process !== config.process) {
    capture.stop();
    capture.start(windows ? executable() : null, config.process);
  }
  clearInterval(ticker);
  ticker = setInterval(tick, config.refresh);
  tick();
}

function applyOverlay(restorePosition = false) {
  if (!overlay || overlay.isDestroyed()) return;
  const current = draft ?? config;
  const { x, y, height } = overlay.getBounds();
  const candidate = current.position ?? { x, y };
  const area = screen.getDisplayMatching({ ...candidate, width: current.width, height }).workArea;
  const clamp = (value, start, size, extent) => Math.max(start, Math.min(start + size - extent, value));
  overlay.setBounds({
    width: current.width,
    height,
    x: restorePosition ? clamp(candidate.x, area.x, area.width, current.width) : x,
    y: restorePosition ? clamp(candidate.y, area.y, area.height, height) : y,
  });
  overlay.setIgnoreMouseEvents(!draft);
  overlay.setFocusable(Boolean(draft));
  send(overlay, 'presentation', { config: current, editing: Boolean(draft) });
}

function windowOptions(page) {
  return {
    show: false,
    title: 'Frame Meter',
    webPreferences: {
      preload: path.join(__dirname, page === 'overlay' ? 'overlay-api.js' : 'settings-api.js'),
      sandbox: true,
      contextIsolation: true,
      nodeIntegration: false,
      devTools: false,
      backgroundThrottling: false,
    },
  };
}

function openSettings() {
  if (settings) {
    settings.focus();
    return;
  }
  draft = normalize(config);
  settings = new BrowserWindow({
    ...windowOptions('settings'),
    width: 880,
    height: 716,
    minWidth: 760,
    minHeight: 540,
    backgroundColor: '#fafafa',
    autoHideMenuBar: true,
  });
  settings.once('ready-to-show', () => settings?.show());
  settings.on('closed', () => {
    settings = null;
    draft = null;
    applyOverlay(true);
    if (app.dock) app.dock.hide();
  });
  if (app.dock) app.dock.show();
  applyOverlay();
  settings.loadFile(path.join(__dirname, 'settings.html'));
}

function save() {
  const [x, y] = overlay.getPosition();
  const next = normalize({ ...draft, position: { x, y } });
  const previous = config;
  const pending = configPath + '.new';
  try {
    fs.mkdirSync(path.dirname(configPath), { recursive: true });
    fs.writeFileSync(pending, JSON.stringify(next, null, 2) + '\n', { mode: 0o600 });
    fs.renameSync(pending, configPath);
  } catch {
    return '保存失败，请检查用户配置目录是否可写。';
  }
  config = next;
  refresh(previous);
  settings.close();
  return '';
}

function registerIpc() {
  ipcMain.handle('settings-state', (event) => event.sender === settings?.webContents
    ? { config: draft, defaults: normalize(defaults), windows, telemetry, version: app.getVersion() } : null);
  ipcMain.handle('preview', (event, changes) => {
    if (event.sender !== settings?.webContents) return;
    draft = normalize({ ...changes, position: config.position });
    applyOverlay();
  });
  ipcMain.handle('save', (event) => event.sender === settings?.webContents ? save() : '设置窗口已关闭。');
  ipcMain.on('reposition', (event) => {
    if (event.sender !== settings?.webContents) return;
    const area = screen.getPrimaryDisplay().workArea;
    overlay.setPosition(area.x + area.width - draft.width - 24, area.y + 24);
  });
  ipcMain.on('cancel', (event) => {
    if (event.sender === settings?.webContents) settings.close();
  });
  ipcMain.handle('choose-presentmon', async (event) => {
    if (!windows || event.sender !== settings?.webContents) return null;
    const { filePaths } = await dialog.showOpenDialog(settings, {
      title: '选择 PresentMon 命令行采集器',
      properties: ['openFile'],
      filters: [{ name: 'PresentMon 可执行文件', extensions: ['exe'] }],
    });
    return filePaths[0] ?? null;
  });
  ipcMain.on('overlay-ready', (event) => {
    if (event.sender !== overlay.webContents) return;
    applyOverlay(true);
    send(overlay, 'telemetry', telemetry);
  });
  ipcMain.on('overlay-height', (event, requested) => {
    if (event.sender !== overlay.webContents || !Number.isFinite(requested)) return;
    const height = Math.max(42, Math.min(500, Math.ceil(requested)));
    const bounds = overlay.getBounds();
    if (bounds.height !== height) overlay.setBounds({ ...bounds, height });
  });
}

function guardNavigation(win) {
  win.webContents.setWindowOpenHandler(() => ({ action: 'deny' }));
  win.webContents.on('will-navigate', (event) => event.preventDefault());
}

app.on('browser-window-created', (_event, win) => guardNavigation(win));
app.on('window-all-closed', () => {});
app.on('will-quit', () => {
  clearInterval(ticker);
  capture.stop();
});

if (!smoke && !app.requestSingleInstanceLock()) {
  app.quit();
} else {
  app.whenReady().then(async () => {
    if (!smoke) {
      try { config = normalize(JSON.parse(fs.readFileSync(configPath, 'utf8'))); } catch { /* Use defaults. */ }
    }
    const area = screen.getPrimaryDisplay().workArea;
    const pos = config.position ?? { x: area.x + area.width - config.width - 24, y: area.y + 24 };
    config.position = pos;
    overlay = new BrowserWindow({
      ...windowOptions('overlay'),
      x: pos.x,
      y: pos.y,
      width: config.width,
      height: 200,
      frame: false,
      transparent: true,
      hasShadow: false,
      alwaysOnTop: true,
      resizable: false,
      skipTaskbar: true,
      focusable: false,
    });
    registerIpc();
    applyOverlay(true);
    refresh();
    const icon = nativeImage.createFromPath(path.join(__dirname,
      process.platform === 'darwin' ? 'trayTemplate.png' : 'tray.png'));
    tray = new Tray(icon);
    tray.setToolTip('Frame Meter');
    tray.setContextMenu(Menu.buildFromTemplate([
      { label: '设置…', click: openSettings },
      { type: 'separator' },
      { label: '退出', click: () => app.quit() },
    ]));
    if (app.dock) app.dock.hide();
    await overlay.loadFile(path.join(__dirname, 'overlay.html'));
    if (!smoke) {
      overlay.showInactive();
      return;
    }
    openSettings();
    await new Promise((resolve, reject) => {
      settings.webContents.once('did-finish-load', resolve);
      settings.webContents.once('did-fail-load', (_event, code, message) => reject(new Error(code + ': ' + message)));
    });
    const fields = await settings.webContents.executeJavaScript(
      "document.querySelectorAll('input').length");
    const screenshot = process.env.FRAME_METER_SMOKE_SCREENSHOT;
    if (screenshot) {
      await new Promise((resolve) => setTimeout(resolve, 650));
      const image = await settings.webContents.capturePage();
      if (!image.isEmpty()) fs.writeFileSync(screenshot, image.toPNG());
    }
    await settings.webContents.executeJavaScript(
      "const field = document.querySelector('[name=width]'); field.value = 360; field.dispatchEvent(new Event('input', { bubbles: true }));");
    await new Promise((resolve) => setTimeout(resolve, 150));
    const previewReady = await settings.webContents.executeJavaScript(
      "document.querySelector('iframe').style.width === '360px' && parseInt(document.querySelector('iframe').style.height) > 40");
    if (!previewReady || fields < 20 || overlay.getBounds().width !== 360 || !tray.getBounds() || !Number.isFinite(telemetry.memory)) {
      throw new Error('Smoke test did not find the expected settings and overlay.');
    }
    await settings.webContents.executeJavaScript(`
      document.querySelector('[name=textOnly]').click();
      document.querySelector('[data-page=metrics-page]').click();
      document.querySelector('[name=fpsPercent]').click();
      const fps = document.querySelector('[data-metric=fps] [data-field=manual]');
      fps.value = 72;
      fps.dispatchEvent(new Event('input', { bubbles: true }));
      document.querySelector('[data-page=appearance-page]').click();
    `);
    await new Promise((resolve) => setTimeout(resolve, 300));
    const textReady = await overlay.webContents.executeJavaScript(`
      document.querySelector('#header').hidden &&
      getComputedStyle(document.querySelector('#panel')).backgroundColor === 'rgba(0, 0, 0, 0)' &&
      document.querySelector('.metric').textContent.replace(/\\s/g, '').includes('FPS:50%') &&
      [...document.querySelectorAll('.track')].every(track => track.hidden)
    `);
    if (!textReady) throw new Error('Text-only FPS preview failed.');
    if (screenshot) {
      const image = await settings.webContents.capturePage();
      fs.writeFileSync(screenshot.replace(/\.png$/, '-text.png'), image.toPNG());
    }
    await new Promise((resolve) => {
      settings.once('closed', resolve);
      settings.close();
    });
    if (overlay.getBounds().width !== defaults.width) throw new Error('Cancel did not restore the overlay.');
    console.log('Settings, overlay, system tray and CPU/RAM sampling initialized.');
    app.quit();
  }).catch((error) => {
    console.error(error);
    app.exit(1);
  });
}
