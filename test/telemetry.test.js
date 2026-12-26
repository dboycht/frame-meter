const assert = require('node:assert/strict');
const { test } = require('node:test');
const { normalize } = require('../src/model');
const { FrameSamples, systemSampler } = require('../src/telemetry');

test('saved display settings retain all metrics and distinguish manual zero from live', () => {
  const input = {
    font: 'PingFang SC', fontSize: 60, width: 370, precision: 2, opacity: 60,
    position: { x: -600, y: 20 }, order: ['memory', 'memory', 'unknown', 'fps'],
    metrics: { cpu: { manual: 0, unit: '％' }, fps: { manual: '' }, memory: { manual: 22.75 } },
  };
  const saved = normalize(JSON.parse(JSON.stringify(normalize(input))));
  assert.equal(saved.fontSize, 36);
  assert.equal(saved.font, input.font);
  assert.deepEqual(saved.order, ['memory', 'fps', 'cpu']);
  assert.deepEqual(saved.position, input.position);
  assert.equal(saved.metrics.cpu.manual, 0);
  assert.equal(saved.metrics.cpu.unit, '％');
  assert.equal(saved.metrics.fps.manual, '');
  assert.equal(saved.metrics.memory.manual, 22.75);
  assert.doesNotThrow(() => normalize(null));
});

test('displayed FPS uses the busiest swap chain and expires old readings', () => {
  const samples = new FrameSamples();
  samples.ingest('\uFEFFApplication,ProcessID,SwapChainAddress,Dropped,MsBetweenDisplayChange', 1);
  samples.ingest('"game, test.exe",11,0x1,0,16', 100);
  samples.ingest('"game, test.exe",11,0x1,0,24', 101);
  samples.ingest('"game, test.exe",11,0x2,0,3', 101);
  samples.ingest('"game, test.exe",11,0x1,1,1', 101);
  samples.ingest('"game, test.exe",11,0x1,0,NA', 101);
  assert.equal(samples.read(102), 50);
  assert.equal(samples.read(2000), null);
});

test('system sampler returns a bounded memory percentage', () => {
  const sample = systemSampler()();
  assert.ok(sample.memory >= 0 && sample.memory <= 100);
  assert.ok(sample.cpu === null || (sample.cpu >= 0 && sample.cpu <= 100));
});
