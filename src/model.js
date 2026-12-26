const metrics = [
  ['fps', '游戏帧率', 'FPS', 144],
  ['cpu', '处理器', '%', 100],
  ['memory', '内存', '%', 100],
];

const defaults = {
  title: '实时性能',
  font: 'system-ui',
  fontSize: 18,
  fontWeight: 600,
  width: 290,
  textColor: '#eaf2ef',
  accentColor: '#b8f76e',
  alertColor: '#ff987d',
  background: '#111b20',
  opacity: 92,
  refresh: 500,
  showUnits: true,
  showBars: true,
  textOnly: false,
  fpsPercent: false,
  fpsTarget: 144,
  precision: 0,
  order: ['fps', 'cpu', 'memory'],
  process: '',
  presentMon: '',
  position: null,
  metrics: {
    fps: { enabled: true, label: '帧率', unit: 'FPS', threshold: 30, manual: '' },
    cpu: { enabled: true, label: 'CPU', unit: '%', threshold: 85, manual: '' },
    memory: { enabled: true, label: '内存', unit: '%', threshold: 85, manual: '' },
  },
};

function number(value, fallback, min, max) {
  const parsed = value === '' || value == null ? NaN : Number(value);
  return Number.isFinite(parsed) ? Math.min(max, Math.max(min, Math.round(parsed))) : fallback;
}

function string(value, fallback, max) {
  return typeof value === 'string' ? value.trim().slice(0, max) : fallback;
}

function color(value, fallback) {
  return typeof value === 'string' && /^#[\da-f]{6}$/i.test(value) ? value : fallback;
}

function normalize(data = {}) {
  if (!data || typeof data !== 'object') data = {};
  const config = { ...defaults };
  for (const key of ['textColor', 'accentColor', 'alertColor', 'background']) {
    config[key] = color(data[key], defaults[key]);
  }
  for (const [key, min, max] of [
    ['fontSize', 10, 36], ['fontWeight', 300, 800], ['width', 200, 480],
    ['opacity', 25, 100], ['refresh', 250, 3000], ['precision', 0, 2],
    ['fpsTarget', 1, 9999],
  ]) {
    config[key] = number(data[key], defaults[key], min, max);
  }
  config.title = string(data.title, defaults.title, 32);
  config.font = string(data.font, defaults.font, 90) || defaults.font;
  config.process = string(data.process, '', 160);
  config.presentMon = string(data.presentMon, '', 4096);
  for (const key of ['showUnits', 'showBars', 'textOnly', 'fpsPercent']) {
    if (typeof data[key] === 'boolean') config[key] = data[key];
  }
  const position = data.position;
  if (Number.isInteger(position?.x) && Number.isInteger(position?.y)) {
    config.position = { x: position.x, y: position.y };
  }
  config.metrics = {};
  const order = Array.isArray(data.order) ? data.order : [];
  config.order = [...new Set([...order.filter((id) => defaults.order.includes(id)), ...defaults.order])];
  for (const [id, , , scale] of metrics) {
    const item = data.metrics?.[id] ?? {};
    const fallback = defaults.metrics[id];
    const max = id === 'fps' ? 9999 : scale;
    config.metrics[id] = {
      enabled: typeof item.enabled === 'boolean' ? item.enabled : fallback.enabled,
      label: string(item.label, fallback.label, 24) || fallback.label,
      unit: string(item.unit, fallback.unit, 10),
      threshold: number(item.threshold, fallback.threshold, 0, max),
      manual: item.manual !== '' && item.manual != null && Number.isFinite(Number(item.manual))
        ? Math.max(0, Math.min(max, Number(item.manual))) : '',
    };
  }
  return config;
}

module.exports = { defaults, normalize };
