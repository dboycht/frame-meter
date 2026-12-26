const panel = document.querySelector('#panel');
const title = document.querySelector('#title');
const header = document.querySelector('#header');
const drag = document.querySelector('#drag');
const rows = document.querySelector('#rows');
const template = document.querySelector('#row');
let config;
let readings = {};
const displayed = new Map();

function updateReadings() {
  for (const [id, row] of displayed) {
    const item = config.metrics[id];
    const manual = item.manual !== '';
    const value = manual ? item.manual : readings[id];
    const alarm = value != null && item.threshold > 0 &&
      (id === 'fps' ? value < item.threshold : value >= item.threshold);
    row.toggleAttribute('data-alarm', alarm);
    const percent = id === 'fps' && config.fpsPercent;
    const scale = id === 'fps' ? config.fpsTarget : 100;
    const reading = percent ? 100 * value / scale : value;
    const unit = percent ? '%' : item.unit;
    const redundant = config.textOnly && id === 'fps' && unit === 'FPS';
    row.querySelector('b').textContent = value == null ? '—' : reading.toFixed(config.precision);
    row.querySelector('small').textContent = [
      config.showUnits && value != null && !redundant ? unit : '', manual ? '手动' : '',
    ].filter(Boolean).join(' ');
    row.querySelector('.track div').style.width = Math.min(100, 100 * (value ?? 0) / scale) + '%';
  }
}

function present(state) {
  config = state.config;
  document.body.classList.toggle('editing', state.editing);
  document.body.classList.toggle('text-only', config.textOnly);
  drag.hidden = !state.editing;
  title.textContent = config.title;
  header.hidden = config.textOnly || (!config.title && !state.editing);
  panel.style.setProperty('--size', config.fontSize + 'px');
  panel.style.setProperty('--weight', config.fontWeight);
  panel.style.setProperty('--font', config.font === 'system-ui' ? 'system-ui' : JSON.stringify(config.font));
  panel.style.setProperty('--ink', config.textColor);
  panel.style.setProperty('--accent', config.accentColor);
  panel.style.setProperty('--alert', config.alertColor);
  panel.style.setProperty('--panel', config.background + Math.round(255 * config.opacity / 100)
    .toString(16).padStart(2, '0'));
  displayed.clear();
  rows.replaceChildren();
  for (const id of config.order) {
    const item = config.metrics[id];
    if (!item.enabled) continue;
    const row = template.content.firstElementChild.cloneNode(true);
    const label = config.textOnly && id === 'fps' && item.label === '帧率' ? 'FPS' : item.label;
    row.querySelector('.label').textContent = config.textOnly ? label.replace(/[:：]$/, '') + ':' : label;
    row.querySelector('.track').hidden = config.textOnly || !config.showBars;
    displayed.set(id, row);
    rows.append(row);
  }
  panel.hidden = !state.editing && !config.title && displayed.size === 0;
  updateReadings();
}

function sample(value) {
  readings = value;
  updateReadings();
}

if (window === window.parent) {
  window.overlay.onPresentation(present);
  window.overlay.onTelemetry(sample);
  new ResizeObserver(() => window.overlay.resize(panel.getBoundingClientRect().height + 2)).observe(panel);
  window.overlay.ready();
} else {
  window.addEventListener('message', (event) => {
    if (event.source !== window.parent) return;
    if (event.data.config) present(event.data);
    if (event.data.readings) sample(event.data.readings);
  });
  new ResizeObserver(() => {
    window.parent.postMessage({ height: Math.ceil(panel.getBoundingClientRect().height + 2) }, '*');
  }).observe(panel);
}
