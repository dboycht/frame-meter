const form = document.querySelector('#settings');
const metrics = document.querySelector('#metrics');
const template = document.querySelector('#metric-row');
const captureFields = document.querySelector('#capture-fields');
const status = document.querySelector('#status');
const error = document.querySelector('#error');
const metricNames = { fps: '游戏 FPS', cpu: 'CPU', memory: '内存' };
const numeric = new Set(['fontSize', 'fontWeight', 'width', 'opacity', 'refresh', 'precision']);
let state;
let config;
let latest;
const preview = document.querySelector('iframe');
const pages = document.querySelectorAll('[data-page]');
for (const button of pages) {
  button.addEventListener('click', () => {
    for (const tab of pages) {
      document.getElementById(tab.dataset.page).hidden = tab !== button;
      if (tab === button) tab.setAttribute('aria-current', 'page');
      else tab.removeAttribute('aria-current');
    }
    document.querySelector('.content').scrollTop = 0;
  });
}

function renderPreview() {
  if (!config) return;
  for (const output of form.querySelectorAll('output')) {
    output.value = config[output.dataset.for];
  }
  preview.style.width = config.width + 'px';
  document.querySelector('.canvas').classList.toggle('text-only', config.textOnly);
  for (const name of ['title', 'opacity', 'background', 'showBars', 'accentColor']) {
    form.elements.namedItem(name).disabled = config.textOnly;
  }
  const target = Math.max(1, Math.min(9999, Math.round(config.fpsTarget || 144)));
  preview.contentWindow.postMessage({ config: { ...config, fpsTarget: target }, readings: latest, editing: false }, '*');
}

preview.addEventListener('load', renderPreview);
window.addEventListener('message', (event) => {
  if (event.source !== preview.contentWindow || !Number.isFinite(event.data.height)) return;
  preview.style.height = event.data.height + 'px';
  preview.style.transform = 'scale(' + Math.min(1, 200 / event.data.height) + ')';
});

function populate() {
  for (const [key, value] of Object.entries(config)) {
    const input = form.elements.namedItem(key);
    if (!input) continue;
    if (input.type === 'checkbox') input.checked = value;
    else input.value = value;
  }
  metrics.replaceChildren();
  for (const [index, id] of config.order.entries()) {
    const row = template.content.firstElementChild.cloneNode(true);
    row.dataset.metric = id;
    row.querySelector('.metric-name span').textContent = metricNames[id];
    for (const input of row.querySelectorAll('[data-field]')) {
      const key = input.dataset.field;
      if (key === 'enabled') input.checked = config.metrics[id][key];
      else input.value = config.metrics[id][key];
      if (key === 'threshold' || key === 'manual') input.max = id === 'fps' ? 9999 : 100;
      if (key !== 'enabled') input.setAttribute('aria-label', metricNames[id] + ' ' +
        { label: '文字', unit: '单位', threshold: '告警线', manual: '手动值' }[key]);
    }
    for (const button of row.querySelectorAll('[data-shift]')) {
      const nextIndex = index + Number(button.dataset.shift);
      button.disabled = nextIndex < 0 || nextIndex >= config.order.length;
      button.setAttribute('aria-label', metricNames[id] + (nextIndex < index ? '上移' : '下移'));
    }
    metrics.append(row);
  }
}

function showStatus() {
  if (!state) return;
  if (!state.windows) {
    status.textContent = '此平台采集 CPU 和内存。游戏帧率可在 Windows 使用 PresentMon 实测。';
  } else if (config.process !== state.config.process || config.presentMon !== state.config.presentMon) {
    status.textContent = '保存后切换采集目标。进程名可在任务管理器的「详细信息」中查看。';
  } else {
    status.textContent = latest?.status ?? '';
  }
}

function changed() {
  renderPreview();
  showStatus();
  return window.settings.preview(config);
}

window.settings.onTelemetry((data) => {
  latest = data;
  preview.contentWindow.postMessage({ readings: data }, '*');
  showStatus();
});
window.settings.state().then((value) => {
  if (!value) return;
  state = value;
  latest ??= state.telemetry;
  config = structuredClone(state.config);
  captureFields.hidden = !state.windows;
  document.querySelector('#version').textContent = 'v' + state.version;
  populate();
  renderPreview();
  showStatus();
});

form.addEventListener('input', (event) => {
  if (!config) return;
  const input = event.target;
  const row = input.closest('[data-metric]');
  let value = input.type === 'checkbox' ? input.checked : input.value;
  if (row && input.dataset.field) {
    if (input.type === 'number' && value !== '') value = Number(value);
    config.metrics[row.dataset.metric][input.dataset.field] = value;
  } else if (input.name) {
    if (numeric.has(input.name) && value !== '') value = Number(value);
    config[input.name] = value;
  }
  changed();
});

metrics.addEventListener('click', (event) => {
  const button = event.target.closest('[data-shift]');
  if (!button || button.disabled) return;
  const id = button.closest('[data-metric]').dataset.metric;
  const index = config.order.indexOf(id);
  config.order.splice(index, 1);
  config.order.splice(index + Number(button.dataset.shift), 0, id);
  populate();
  changed();
});

document.querySelector('#browse').addEventListener('click', async () => {
  const file = await window.settings.choosePresentMon();
  if (!file) return;
  form.elements.presentMon.value = file;
  config.presentMon = file;
  changed();
});
document.querySelector('#reset').addEventListener('click', async () => {
  if (!state) return;
  config = structuredClone(state.defaults);
  populate();
  await changed();
  window.settings.reposition();
});
document.querySelector('#position').addEventListener('click', () => window.settings.reposition());
document.querySelector('#cancel').addEventListener('click', () => window.settings.cancel());
document.addEventListener('keydown', (event) => {
  if (event.key === 'Escape') window.settings.cancel();
});
form.addEventListener('submit', async (event) => {
  event.preventDefault();
  if (!config) return;
  await changed();
  error.textContent = await window.settings.save();
});

form.addEventListener('invalid', (event) => {
  const page = event.target.closest('section');
  if (page?.hidden) document.querySelector('[data-page="' + page.id + '"]').click();
}, true);
