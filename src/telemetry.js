const fs = require('node:fs');
const os = require('node:os');
const { spawn } = require('node:child_process');
const { createInterface } = require('node:readline');
const { performance } = require('node:perf_hooks');
const { Readable } = require('node:stream');
const { StringDecoder } = require('node:string_decoder');

function cpuTotals() {
  const times = os.cpus().map((core) => core.times);
  return times.reduce(({ total, idle }, core) => ({
    total: total + core.user + core.nice + core.sys + core.idle + core.irq,
    idle: idle + core.idle,
  }), { total: 0, idle: 0 });
}

function memoryUsage() {
  if (process.platform === 'linux') {
    try {
      const meminfo = fs.readFileSync('/proc/meminfo', 'utf8');
      const available = Number(/^MemAvailable:\s+(\d+)/m.exec(meminfo)?.[1]);
      const total = Number(/^MemTotal:\s+(\d+)/m.exec(meminfo)?.[1]);
      if (total > 0 && Number.isFinite(available)) return 100 * (1 - available / total);
    } catch { /* Use the OS free-memory estimate when procfs is unavailable. */ }
  }
  return 100 * (1 - os.freemem() / os.totalmem());
}

function systemSampler() {
  let previous = cpuTotals();
  return () => {
    const current = cpuTotals();
    const total = current.total - previous.total;
    const idle = current.idle - previous.idle;
    previous = current;
    return {
      cpu: total > 0 ? Math.max(0, Math.min(100, 100 * (1 - idle / total))) : null,
      memory: memoryUsage(),
    };
  };
}

const windowMs = 1500;

function presentMonLines(stdout) {
  async function* decode() {
    let prefix = Buffer.alloc(0);
    let decoder;
    for await (let chunk of stdout) {
      if (!decoder) {
        chunk = Buffer.concat([prefix, chunk]);
        if (chunk.length < 2) {
          prefix = chunk;
          continue;
        }
        const utf16 = chunk[0] === 0xff && chunk[1] === 0xfe;
        decoder = new StringDecoder(utf16 ? 'utf16le' : 'utf8');
        if (utf16) chunk = chunk.subarray(2);
      }
      yield decoder.write(chunk);
    }
    yield decoder ? decoder.end() : prefix.toString('utf8');
  }
  return createInterface({ input: Readable.from(decode()), crlfDelay: Infinity });
}

class FrameSamples {
  constructor() {
    this.columns = null;
    this.streams = new Map();
  }

  ingest(line, now) {
    const fields = Array.from(line.matchAll(/(?:^|,)(?:"((?:[^"]|"")*)"|([^,]*))/g),
      (field) => field[1]?.replaceAll('""', '"') ?? field[2]);
    fields[0] = fields[0]?.replace(/^\uFEFF/, '');
    if (fields[0]?.toLowerCase() === 'application') {
      this.columns = Object.fromEntries(fields.map((name, index) => [name.toLowerCase(), index]));
      return;
    }
    const columns = this.columns;
    if (!columns) return;
    const duration = Number(fields[columns.msbetweendisplaychange]);
    if (!Number.isFinite(duration) || duration <= 0 || fields[columns.dropped] === '1') return;
    const key = fields[columns.processid] + ':' + fields[columns.swapchainaddress];
    if (!this.streams.has(key)) this.streams.set(key, []);
    this.streams.get(key).push({ now, duration });
  }

  read(now) {
    let main = [];
    for (const [key, samples] of this.streams) {
      const recent = samples.filter((sample) => now - sample.now <= windowMs);
      if (recent.length === 0) this.streams.delete(key);
      else this.streams.set(key, recent);
      if (recent.length > main.length) main = recent;
    }
    return main.length > 0 ? 1000 * main.length /
      main.reduce((sum, sample) => sum + sample.duration, 0) : null;
  }
}

class FpsCapture {
  start(binary, target) {
    if (process.platform !== 'win32') {
      this.status = '游戏帧率仅在 Windows 采集';
      return;
    }
    if (!target) {
      this.status = '在设置中填写游戏进程名';
      return;
    }
    if (!binary) {
      this.status = '在设置中选择 PresentMon.exe';
      return;
    }
    this.status = '等待游戏画面';
    const session = 'FrameMeter-' + process.pid + '-' + Date.now();
    const options = { windowsHide: true };
    const child = spawn(binary, [
      '--process_name', target, '--session_name', session, '--output_stdout',
      '--no_console_stats', '--no_track_input', '--no_track_gpu', '--exclude_dropped', '--v1_metrics',
    ], options);
    const samples = new FrameSamples();
    const capture = { binary, options, session, child, samples };
    this.capture = capture;
    const lines = presentMonLines(child.stdout);
    lines.on('line', (line) => samples.ingest(line, performance.now()));
    lines.on('error', () => {
      if (this.capture === capture) this.status = '无法读取 PresentMon 输出';
    });
    let errors = '';
    child.stderr.on('data', (chunk) => { errors = (errors + chunk.toString()).slice(-300); });
    child.on('error', (error) => {
      if (this.capture === capture) this.status = '无法启动 PresentMon (' + error.code + ')';
    });
    child.on('close', (code) => {
      if (this.capture !== capture) return;
      if (code !== null) {
        this.status = /privileg|access.denied|administrator|elevat/i.test(errors)
          ? '采集权限不足，请检查 Performance Log Users 或使用管理员启动'
          : 'PresentMon 已退出（' + code + '）';
      }
    });
  }

  stop() {
    const capture = this.capture;
    this.capture = null;
    if (!capture?.child.pid) return;
    const { binary, options, session, child } = capture;
    const cleanup = spawn(binary, ['--session_name', session, '--terminate_existing_session'],
      { ...options, stdio: 'ignore' });
    cleanup.on('error', () => child.kill());
    cleanup.on('close', () => {
      if (child.exitCode === null) child.kill();
    });
    cleanup.unref();
  }

  read() {
    const fps = this.capture?.samples.read(performance.now()) ?? null;
    return { fps, status: fps == null ? this.status : '正在采集' };
  }
}

module.exports = { systemSampler, FrameSamples, FpsCapture, presentMonLines };
