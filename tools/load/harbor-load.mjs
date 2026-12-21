#!/usr/bin/env node
// tools/load/harbor-load.mjs -- offline E2E load harness for the Harbor CLI.
//
// Drives real `harbor ask` / `harbor serve` / `harbor ipc-smoke` processes against a
// local scripted OpenAI-compatible provider (tools/load/fake-provider.mjs). No API
// keys, no paid calls, localhost only. Records per-process wall/CPU/RSS/threads,
// provider request stats, and keeps each run's HARBOR_HOME logs, flight-recorder
// traces, session JSONL, spill files and injected workspace fixtures.
//
// Usage:
//   tools/load/harbor-load.mjs --binary <path> --profile <name> [options]
//
// Options:
//   --binary PATH          Harbor.App.Cli executable (or HARBOR_LOAD_BINARY)
//   --out DIR              Artifact root (default ~/Projects/harbor-load/<run-id>)
//   --profile NAME         Scenario profile from tools/load/profiles.json (default smoke)
//   --list-profiles        Print profile names and descriptions, then exit
//   --clients N            Override ask clients per scenario (all ask scenarios)
//   --turns N              Override ask turns per scenario
//   --batch N              Override ask tool calls per turn
//   --tools basic|large|mixed   Override tool plan
//   --subagents N          Override background subagents
//   --rounds N             Override sequential rounds per scenario
//   --timeout-seconds N    Override per-client timeout (kill process group on expiry)
//   --chunk-delay-ms N     Override streamed text chunk delay
//   --dotnet-trace PATH    Optional dotnet-trace .dll/executable; wraps ask clients
//   --cleanup              Remove fixture work directories after the run (homes kept)
//   --no-check             Skip the automatic analyzer --check pass
//   --help                 Show this help
//
// Exit codes: 0 all scenarios and checks passed; 1 scenario/check failure; 2 usage/setup error.
//
// Linux /proc is used for per-process CPU/RSS/threads sampling; on other OSes the
// run still works and those fields are reported as null. Report-only numbers are
// never pass/fail gates; analyze.mjs lists the invariant checks separately.

import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawn, spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const PROVIDER = path.join(HERE, 'fake-provider.mjs');
const ANALYZER = path.join(HERE, 'analyze.mjs');
const PROFILES = JSON.parse(fs.readFileSync(path.join(HERE, 'profiles.json'), 'utf8'));
const MODEL = 'harbor-1';

function usage() {
  const text = fs.readFileSync(new URL(import.meta.url), 'utf8');
  const lines = text.split('\n').filter((line) => line.startsWith('//')).slice(0, 34);
  for (const line of lines) console.log(line.replace(/^\/\/ ?/, ''));
}

function fail(message, code = 2) {
  console.error('harbor-load: ' + message);
  process.exit(code);
}

function parseArgs(argv) {
  const opts = { profile: 'smoke', out: '', binary: process.env.HARBOR_LOAD_BINARY || '', cleanup: false, check: true };
  const take = (i, name) => {
    if (i + 1 >= argv.length) fail(`missing value for ${name}`);
    return argv[i + 1];
  };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    switch (arg) {
      case '--help': case '-h': usage(); process.exit(0); break;
      case '--list-profiles':
        for (const [name, p] of Object.entries(PROFILES)) console.log(`${name.padEnd(20)} ${p.description}`);
        process.exit(0);
        break;
      case '--binary': opts.binary = take(i, arg); i++; break;
      case '--out': opts.out = take(i, arg); i++; break;
      case '--profile': opts.profile = take(i, arg); i++; break;
      case '--clients': opts.clients = Number(take(i, arg)); i++; break;
      case '--turns': opts.turns = Number(take(i, arg)); i++; break;
      case '--batch': opts.batch = Number(take(i, arg)); i++; break;
      case '--tools': opts.tools = take(i, arg); i++; break;
      case '--subagents': opts.subagents = Number(take(i, arg)); i++; break;
      case '--rounds': opts.rounds = Number(take(i, arg)); i++; break;
      case '--timeout-seconds': opts.timeoutSeconds = Number(take(i, arg)); i++; break;
      case '--chunk-delay-ms': opts.chunkDelayMs = Number(take(i, arg)); i++; break;
      case '--dotnet-trace': opts.dotnetTrace = take(i, arg); i++; break;
      case '--cleanup': opts.cleanup = true; break;
      case '--no-check': opts.check = false; break;
      default: fail(`unknown option: ${arg}`);
    }
  }
  for (const k of ['clients', 'turns', 'batch', 'subagents', 'rounds', 'timeoutSeconds', 'chunkDelayMs']) {
    if (opts[k] !== undefined && (!Number.isFinite(opts[k]) || opts[k] < 0)) fail(`invalid value for --${k}`);
  }
  if (opts.tools && !['basic', 'large', 'mixed'].includes(opts.tools)) fail('--tools must be basic, large, or mixed');
  return opts;
}

function resolveBinary(spec) {
  if (!spec) return '';
  if (spec.includes('/')) {
    const abs = path.resolve(spec);
    try { fs.accessSync(abs, fs.constants.X_OK); return abs; } catch { fail(`binary is not executable: ${abs}`); }
  }
  for (const dir of (process.env.PATH || '').split(path.delimiter)) {
    if (!dir) continue;
    const candidate = path.join(dir, spec);
    try { fs.accessSync(candidate, fs.constants.X_OK); return candidate; } catch { /* next */ }
  }
  fail(`binary not found on PATH: ${spec}`);
}

function scrubEnv(extra) {
  const env = {};
  for (const [key, value] of Object.entries(process.env)) {
    if (/^(HARBOR_|ANTHROPIC_|OPENAI_|OPENROUTER_|DEEPSEEK_|GROQ_|MISTRAL_|XAI_|TOGETHER_|FIREWORKS_|CEREBRAS_|KILO|KILOCODE|GEMINI_|GOOGLE_|AZURE_|COHERE_|PERPLEXITY_|EXA_|CONTEXT7_)/i.test(key)) continue;
    if (/(API_KEY|_TOKEN|_SECRET|PASSWORD|CREDENTIAL)/i.test(key)) continue;
    env[key] = value;
  }
  env.HARBOR_LOAD_FAKE_KEY = 'offline-fake-key';
  env.DOTNET_NOLOGO = '1';
  env.DOTNET_CLI_TELEMETRY_OPTOUT = '1';
  return Object.assign(env, extra || {});
}

function applyOverrides(profileName, opts) {
  if (!PROFILES[profileName]) fail(`unknown profile '${profileName}'. Profiles: ${Object.keys(PROFILES).join(', ')}`);
  const profile = PROFILES[profileName];
  const scenarios = profile.scenarios.map((source) => {
    const s = { ...source };
    if (s.kind === 'ask') {
      if (opts.clients !== undefined) s.clients = opts.clients;
      if (opts.turns !== undefined) s.turns = opts.turns;
      if (opts.batch !== undefined) s.batch = opts.batch;
      if (opts.tools !== undefined) s.tools = opts.tools;
      if (opts.subagents !== undefined && s.mode === 'parentTasks') s.subagents = opts.subagents;
      if (opts.timeoutSeconds !== undefined) s.timeoutSeconds = opts.timeoutSeconds;
      if (opts.chunkDelayMs !== undefined) s.chunkDelayMs = opts.chunkDelayMs;
    } else if (opts.timeoutSeconds !== undefined) {
      s.timeoutSeconds = opts.timeoutSeconds;
    }
    s.rounds = opts.rounds !== undefined ? opts.rounds : (source.rounds || 1);
    return s;
  });
  return scenarios;
}

function writeJson(file, value, pretty = true) {
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, JSON.stringify(value, null, pretty ? 2 : 0) + '\n');
}

function writeHome(homeRoot, port, withSkills = 0, workspace = '') {
  const harborDir = path.join(homeRoot, '.harbor');
  fs.mkdirSync(path.join(harborDir, 'providers'), { recursive: true });
  fs.mkdirSync(path.join(harborDir, 'logs'), { recursive: true });
  fs.mkdirSync(path.join(harborDir, 'sessions'), { recursive: true });
  writeJson(path.join(harborDir, 'config.json'), {
    provider: 'fake',
    model: 'fake/' + MODEL,
    agent: 'code',
    onboarded: true,
    maxSteps: 1000,
  });
  writeJson(path.join(harborDir, 'providers', 'fake.json'), {
    id: 'fake',
    displayName: 'Harbor load harness fake provider',
    description: 'Local deterministic OpenAI-compatible provider. No API keys, localhost only.',
    baseUrl: `http://127.0.0.1:${port}`,
    apiType: 'openai-compatible',
    authType: 'bearer',
    authEnvVar: 'HARBOR_LOAD_FAKE_KEY',
    models: [{
      id: MODEL,
      providerId: 'fake',
      displayName: 'Load Harness Fake Model',
      contextWindow: 4000000,
      maxOutputTokens: 4096,
      supportsReasoning: false,
      supportsVision: false,
      supportsToolUse: true,
      pricing: { inputPerMillion: 0, outputPerMillion: 0 },
      promptTemplate: 'openai',
    }],
  });
  if (withSkills > 0 && workspace) {
    const skillsRoot = path.join(workspace, '.harbor', 'skills');
    fs.mkdirSync(skillsRoot, { recursive: true });
    for (let i = 1; i <= withSkills; i++) {
      const id = String(i).padStart(3, '0');
      const dir = path.join(skillsRoot, `skill-${id}`);
      fs.mkdirSync(dir, { recursive: true });
      fs.writeFileSync(path.join(dir, 'SKILL.md'),
        `---\nname: skill-${id}\ndescription: Deterministic test skill ${id} for prompt catalog load profiling.\n---\nBody of skill ${id}.\n`);
    }
  }
}

function writeWorkspace(work, scenario) {
  fs.mkdirSync(path.join(work, 'big'), { recursive: true });
  fs.mkdirSync(path.join(work, 'src'), { recursive: true });
  fs.writeFileSync(path.join(work, 'fixture-a.txt'),
    'alpha one\nbeta two\ngamma three\ndelta four\nepsilon five\nzeta six\neta seven\ntheta eight\niota nine\nkappa ten\n');
  fs.writeFileSync(path.join(work, 'fixture-b.txt'),
    'alpha line A\nbravo line B\ncharlie line C\ndelta line D\necho line E\nfoxtrot line F\ngolf line G\nhotel line H\nindia line I\njuliet line J\n');
  const lines = [];
  for (let i = 1; i <= 1200; i++) {
    lines.push(i % 300 === 0
      ? `needle line ${i} alpha delta epsilon`
      : `line ${i} lorem ipsum dolor sit amet consectetur adipiscing elit sed do eiusmod tempor`);
  }
  fs.writeFileSync(path.join(work, 'big', 'large.txt'), lines.join('\n') + '\n');
  fs.writeFileSync(path.join(work, 'src', 'editable.txt'), 'alpha\nbeta\ngamma\n');
  if (scenario.skills > 0) {
    const skillsRoot = path.join(work, '.harbor', 'skills');
    fs.mkdirSync(skillsRoot, { recursive: true });
    for (let i = 1; i <= scenario.skills; i++) {
      const id = String(i).padStart(3, '0');
      const dir = path.join(skillsRoot, `skill-${id}`);
      fs.mkdirSync(dir, { recursive: true });
      fs.writeFileSync(path.join(dir, 'SKILL.md'),
        `---\nname: skill-${id}\ndescription: Deterministic test skill ${id} for prompt catalog load profiling.\n---\nBody of skill ${id}.\n`);
    }
  }
}

function findDotnet() {
  for (const dir of (process.env.PATH || '').split(path.delimiter)) {
    const candidate = path.join(dir, 'dotnet');
    try { fs.accessSync(candidate, fs.constants.X_OK); return candidate; } catch { /* next */ }
  }
  return '';
}

function runMeasured({ cmd, args, cwd, env, prefix, timeoutMs }) {
  return new Promise((resolve) => {
    const outPath = prefix + '.out';
    const errPath = prefix + '.err';
    const metricsPath = prefix + '.metrics.json';
    const outFd = fs.openSync(outPath, 'w');
    const errFd = fs.openSync(errPath, 'w');
    const start = process.hrtime.bigint();
    const child = spawn(cmd, args, { cwd, env, stdio: ['ignore', outFd, errFd], detached: true });
    let peakRss = 0, peakHwm = 0, peakThreads = 0, lastU = 0, lastS = 0, lastCU = 0, lastCS = 0, samples = 0;
    let timedOut = false, closed = false;
    const poll = () => {
      if (closed) return;
      try {
        const status = fs.readFileSync(`/proc/${child.pid}/status`, 'utf8');
        for (const line of status.split('\n')) {
          if (line.startsWith('VmRSS:')) peakRss = Math.max(peakRss, parseInt(line.split(/\s+/)[1], 10) || 0);
          else if (line.startsWith('VmHWM:')) peakHwm = Math.max(peakHwm, parseInt(line.split(/\s+/)[1], 10) || 0);
          else if (line.startsWith('Threads:')) peakThreads = Math.max(peakThreads, parseInt(line.split(/\s+/)[1], 10) || 0);
        }
      } catch { /* process exited */ }
      try {
        const stat = fs.readFileSync(`/proc/${child.pid}/stat`, 'utf8');
        const rp = stat.lastIndexOf(')');
        const f = stat.slice(rp + 2).split(' ');
        lastU = parseInt(f[11], 10) || 0;
        lastS = parseInt(f[12], 10) || 0;
        lastCU = parseInt(f[13], 10) || 0;
        lastCS = parseInt(f[14], 10) || 0;
        samples++;
      } catch { /* process exited */ }
    };
    const timer = setInterval(poll, 2);
    poll();
    const timeout = setTimeout(() => {
      timedOut = true;
      try { process.kill(-child.pid, 'SIGKILL'); } catch { /* gone */ }
      try { child.kill('SIGKILL'); } catch { /* gone */ }
    }, Math.max(1, timeoutMs));
    const finish = (code, signal, error) => {
      if (closed) return;
      closed = true;
      clearInterval(timer);
      clearTimeout(timeout);
      poll();
      const wallMs = Number(process.hrtime.bigint() - start) / 1e6;
      const userMs = lastU * 10 + lastCU * 10;
      const sysMs = lastS * 10 + lastCS * 10;
      const metrics = {
        command: path.basename(cmd),
        exit: code,
        signal,
        error: error ? String(error.message || error) : null,
        timedOut,
        wall_ms: Math.round(wallMs * 10) / 10,
        user_ms: Math.round(userMs * 10) / 10,
        sys_ms: Math.round(sysMs * 10) / 10,
        cpu_ms: Math.round((userMs + sysMs) * 10) / 10,
        peak_rss_kb: peakRss,
        peak_hwm_kb: peakHwm,
        peak_threads: peakThreads,
        samples,
      };
      try { fs.closeSync(outFd); fs.closeSync(errFd); } catch { /* ignore */ }
      writeJson(metricsPath, metrics);
      resolve(metrics);
    };
    child.on('error', (error) => finish(null, null, error));
    child.on('close', (code, signal) => finish(code, signal, null));
  });
}

function waitForFile(file, timeoutMs) {
  const start = Date.now();
  return new Promise((resolve) => {
    const tick = () => {
      if (fs.existsSync(file)) { try { resolve(fs.readFileSync(file, 'utf8')); return; } catch { /* retry */ } }
      if (Date.now() - start >= timeoutMs) { resolve(null); return; }
      setTimeout(tick, 25);
    };
    tick();
  });
}

async function startProvider(scenario, serverDir) {
  const portFile = path.join(serverDir, 'provider.port');
  const statsPath = path.join(serverDir, 'server-stats.json');
  const logPath = path.join(serverDir, 'server.log');
  const logFd = fs.openSync(logPath, 'w');
  const args = [PROVIDER,
    '--port', '0',
    '--port-file', portFile,
    '--stats', statsPath,
    '--tool-turns', String(scenario.turns ?? 0),
    '--batch', String(scenario.batch ?? 1),
    '--tool-plan', scenario.tools || 'basic',
    '--subagents', String(scenario.subagents ?? 0),
    '--sub-turns', String(scenario.subTurns ?? 0),
    '--sub-batch', String(scenario.subBatch ?? 2),
    '--parent-turns', String(scenario.parentTurns ?? 0),
    '--parent-batch', String(scenario.parentBatch ?? 2),
    '--chunk-delay-ms', String(scenario.chunkDelayMs ?? 0),
    '--model', MODEL,
  ];
  const child = spawn(process.execPath, args, { env: scrubEnv(), stdio: ['ignore', logFd, logFd] });
  const content = await waitForFile(portFile, 5000);
  fs.closeSync(logFd);
  if (!content) {
    try { child.kill('SIGKILL'); } catch { /* ignore */ }
    throw new Error('fake provider did not write its port file');
  }
  const port = JSON.parse(content).port;
  const stop = async () => {
    if (child.exitCode !== null || child.signalCode !== null) return;
    const exited = new Promise((resolve) => child.once('close', resolve));
    child.kill('SIGTERM');
    const raced = await Promise.race([exited.then(() => true), new Promise((r) => setTimeout(() => r(false), 2000))]);
    if (!raced && child.exitCode === null && child.signalCode === null) {
      child.kill('SIGKILL');
      await exited;
    }
  };
  return { port, statsPath, logPath, stop, pid: child.pid };
}

function promptFor(scenario, runToken, clientIndex) {
  if (scenario.mode === 'parentTasks') return `CONV_PARENT_TASKS_${runToken}_${clientIndex}`;
  if (scenario.mode === 'parentFg') return `CONV_PARENT_FG_${runToken}_${clientIndex}`;
  return `CONV_PLAIN_${runToken}_${clientIndex}`;
}

function expectedFor(scenario) {
  const clients = scenario.clients ?? 1;
  if (scenario.kind === 'daemon') {
    return { clients: 0, requests: 0, sessions: 0, traces: 0, subagents: 0, keys: 0 };
  }
  if (scenario.mode === 'parentTasks') {
    const subs = scenario.subagents ?? 0;
    const per = { requests: (scenario.parentTurns ?? 0) + 2 + subs * ((scenario.subTurns ?? 0) + 1), sessions: 1 + subs, traces: 1 + subs };
    return { clients, requests: per.requests * clients, sessions: per.sessions * clients, traces: per.traces * clients, subagents: subs * clients, keys: (1 + subs) * clients };
  }
  if (scenario.mode === 'parentFg') {
    const per = { requests: (scenario.parentTurns ?? 0) + 2 + ((scenario.subTurns ?? 0) + 1), sessions: 2, traces: 2 };
    return { clients, requests: per.requests * clients, sessions: per.sessions * clients, traces: per.traces * clients, subagents: clients, keys: 2 * clients };
  }
  const perReq = (scenario.turns ?? 0) + 1;
  return { clients, requests: perReq * clients, sessions: clients, traces: clients, subagents: 0, keys: clients };
}

async function runAskScenario(scenario, round, scenarioDir, binary, opts, globalInfo) {
  fs.mkdirSync(scenarioDir, { recursive: true });
  const work = path.join(scenarioDir, 'work');
  writeWorkspace(work, scenario);
  const serverDir = path.join(scenarioDir, 'server');
  fs.mkdirSync(serverDir, { recursive: true });
  const provider = await startProvider(scenario, serverDir);
  try {
    const clients = scenario.clients ?? 1;
    const isolated = Boolean(scenario.isolatedHomes) && clients > 1;
    const homeRoots = [];
    for (let i = 0; i < clients; i++) {
      const root = isolated ? path.join(scenarioDir, 'homes', `client-${i + 1}`) : path.join(scenarioDir, 'homes', 'shared');
      if (isolated || i === 0) {
        writeHome(root, provider.port, scenario.skills || 0, work);
        homeRoots.push(root);
      }
    }
    const runToken = sanitizeToken(`${globalInfo.runId}_${scenario.name}_${round}`);
    const baseEnv = { HARBOR_TUI: 'plain', HARBOR_SKIP_ONBOARDING: '1' };
    const dotnet = opts.dotnetTrace ? findDotnet() : '';
    const promises = [];
    const clientMeta = [];
    for (let i = 0; i < clients; i++) {
      const homeRoot = isolated ? path.join(scenarioDir, 'homes', `client-${i + 1}`) : path.join(scenarioDir, 'homes', 'shared');
      const env = scrubEnv({
        ...baseEnv,
        HOME: homeRoot,
        HARBOR_HOME: path.join(homeRoot, '.harbor'),
      });
      const prompt = promptFor(scenario, runToken, i);
      const prefix = path.join(scenarioDir, `client-${i + 1}`);
      let cmd = binary;
      let args = ['ask', prompt, '--timings'];
      if (opts.dotnetTrace) {
        const tracePath = prefix + '.nettrace';
        const traceArgs = ['collect', '--profile', 'dotnet-sampled-thread-time', '--format', 'Speedscope', '-o', tracePath, '--', binary, ...args];
        if (opts.dotnetTrace.endsWith('.dll')) {
          if (!dotnet) throw new Error('dotnet executable not found for --dotnet-trace');
          args = [opts.dotnetTrace, ...traceArgs];
          cmd = dotnet;
          env.DOTNET_ROLL_FORWARD = 'Major';
        } else {
          args = traceArgs;
          cmd = opts.dotnetTrace;
        }
      }
      clientMeta.push({ index: i + 1, prefix, prompt, home: homeRoot });
      promises.push(runMeasured({
        cmd,
        args,
        cwd: work,
        env,
        prefix,
        timeoutMs: (scenario.timeoutSeconds ?? 120) * 1000,
      }).then((metrics) => ({ index: i + 1, ...metrics, prefix, home: homeRoot })));
    }
    const metrics = await Promise.all(promises);
    await provider.stop();
    return {
      name: scenario.name,
      kind: 'ask',
      round,
      scenario,
      dir: scenarioDir,
      work,
      homes: homeRoots,
      clients: metrics,
      server: { pid: provider.pid, statsPath: provider.statsPath, logPath: provider.logPath },
      expected: expectedFor(scenario),
      exitOk: metrics.every((m) => m.exit === 0 && !m.timedOut),
      timedOut: metrics.some((m) => m.timedOut),
      finishedAt: new Date().toISOString(),
    };
  } catch (error) {
    try { await provider.stop(); } catch { /* ignore */ }
    throw error;
  }
}

function sanitizeToken(value) {
  return value.replace(/[^A-Za-z0-9_-]/g, '_').slice(0, 120);
}

function pollDaemon(pid) {
  const state = { peakRss: 0, peakHwm: 0, peakThreads: 0, lastU: 0, lastS: 0 };
  const read = () => {
    try {
      const status = fs.readFileSync(`/proc/${pid}/status`, 'utf8');
      for (const line of status.split('\n')) {
        if (line.startsWith('VmRSS:')) state.peakRss = Math.max(state.peakRss, parseInt(line.split(/\s+/)[1], 10) || 0);
        else if (line.startsWith('VmHWM:')) state.peakHwm = Math.max(state.peakHwm, parseInt(line.split(/\s+/)[1], 10) || 0);
        else if (line.startsWith('Threads:')) state.peakThreads = Math.max(state.peakThreads, parseInt(line.split(/\s+/)[1], 10) || 0);
      }
    } catch { /* exited */ }
    try {
      const stat = fs.readFileSync(`/proc/${pid}/stat`, 'utf8');
      const rp = stat.lastIndexOf(')');
      const f = stat.slice(rp + 2).split(' ');
      state.lastU = parseInt(f[11], 10) || 0;
      state.lastS = parseInt(f[12], 10) || 0;
    } catch { /* exited */ }
    return { rss: state.peakRss, hwm: state.peakHwm, threads: state.peakThreads, cpuJiffies: state.lastU + state.lastS };
  };
  return { read };
}

async function runDaemonScenario(scenario, round, scenarioDir, binary, opts) {
  fs.mkdirSync(scenarioDir, { recursive: true });
  const work = path.join(scenarioDir, 'work');
  writeWorkspace(work, scenario);
  const homeRoot = path.join(scenarioDir, 'homes', 'shared');
  const serverDir = path.join(scenarioDir, 'server');
  fs.mkdirSync(serverDir, { recursive: true });
  const provider = await startProvider({ ...scenario, turns: 0, batch: 1, subagents: 0, parentTurns: 0 }, serverDir);
  writeHome(homeRoot, provider.port, 0, work);
  const harborDir = path.join(homeRoot, '.harbor');
  // Unix domain socket paths are limited to 108 bytes; use a short relative name
  // resolved from the scenario work directory (both serve and ipc-smoke run there).
  const pipeBase = `h-ipc-${round}-${process.pid}`;
  try { fs.rmSync(path.join(work, pipeBase + '.sock'), { force: true }); } catch { /* ignore */ }
  const serveOut = path.join(scenarioDir, 'serve.out');
  const serveErr = path.join(scenarioDir, 'serve.err');
  const outFd = fs.openSync(serveOut, 'w');
  const errFd = fs.openSync(serveErr, 'w');
  const env = scrubEnv({
    HOME: homeRoot,
    HARBOR_HOME: harborDir,
    HARBOR_TUI: 'plain',
    HARBOR_SKIP_ONBOARDING: '1',
    HARBOR_IPC_PIPE: pipeBase,
  });
  const start = process.hrtime.bigint();
  const serve = spawn(binary, ['serve'], { cwd: work, env, stdio: ['ignore', outFd, errFd], detached: true });
  let clients = [];
  let idle = null;
  let serveMetrics = null;
  try {
    const listening = await waitForText(serveOut, 'daemon listening', (scenario.timeoutSeconds ?? 60) * 1000);
    if (!listening) throw new Error('daemon did not report listening');
    const poller = pollDaemon(serve.pid);
    const before = poller.read();
    const idleStart = process.hrtime.bigint();
    await new Promise((r) => setTimeout(r, Math.max(0, scenario.idleSeconds ?? 2) * 1000));
    const after = poller.read();
    idle = {
      wall_ms: Math.round(Number(process.hrtime.bigint() - idleStart) / 1e6 * 10) / 10,
      cpu_ms: Math.round((after.cpuJiffies - before.cpuJiffies) * 10 * 10) / 10,
      peak_rss_kb: after.rss,
      peak_hwm_kb: after.hwm,
      peak_threads: after.threads,
    };
    const smokePrefix = path.join(scenarioDir, 'client-1');
    const clientEnv = scrubEnv({
      HOME: homeRoot,
      HARBOR_HOME: harborDir,
      HARBOR_TUI: 'plain',
      HARBOR_SKIP_ONBOARDING: '1',
      HARBOR_IPC_PIPE: pipeBase,
    });
    const m = await runMeasured({
      cmd: binary,
      args: ['ipc-smoke', 'registered-provider'],
      cwd: work,
      env: clientEnv,
      prefix: smokePrefix,
      timeoutMs: (scenario.timeoutSeconds ?? 60) * 1000,
    });
    clients = [{ index: 1, ...m, prefix: smokePrefix, home: homeRoot }];
  } finally {
    try {
      const poller = pollDaemon(serve.pid);
      const exited = new Promise((resolve) => serve.once('close', resolve));
      if (serve.exitCode === null && serve.signalCode === null) {
        serve.kill('SIGTERM');
        const raced = await Promise.race([exited.then(() => true), new Promise((r) => setTimeout(() => r(false), 5000))]);
        if (!raced && serve.exitCode === null && serve.signalCode === null) {
          serve.kill('SIGKILL');
          await exited;
        }
      }
      const end = poller.read();
      serveMetrics = {
        wall_ms: Math.round(Number(process.hrtime.bigint() - start) / 1e6 * 10) / 10,
        cpu_ms: end.cpuJiffies * 10,
        peak_rss_kb: end.rss,
        peak_hwm_kb: end.hwm,
        peak_threads: end.threads,
      };
    } catch { /* ignore */ }
    try { fs.closeSync(outFd); fs.closeSync(errFd); } catch { /* ignore */ }
    await provider.stop();
  }
  return {
    name: scenario.name,
    kind: 'daemon',
    round,
    scenario,
    dir: scenarioDir,
    work,
    homes: [homeRoot],
    clients,
    server: { pid: provider.pid, statsPath: provider.statsPath, logPath: provider.logPath },
    daemon: { idle, serve: serveMetrics, outPath: serveOut, errPath: serveErr },
    expected: expectedFor(scenario),
    exitOk: Boolean(clients.length && clients[0].exit === 0 && !clients[0].timedOut && idle),
    timedOut: clients.some((m) => m.timedOut),
    finishedAt: new Date().toISOString(),
  };
}

function waitForText(file, needle, timeoutMs) {
  const start = Date.now();
  return new Promise((resolve) => {
    const tick = () => {
      try {
        if (fs.readFileSync(file, 'utf8').includes(needle)) { resolve(true); return; }
      } catch { /* not written yet */ }
      if (Date.now() - start >= timeoutMs) { resolve(false); return; }
      setTimeout(tick, 25);
    };
    tick();
  });
}

async function main() {
  const opts = parseArgs(process.argv.slice(2));
  const binary = resolveBinary(opts.binary);
  if (!binary) fail('pass --binary PATH or set HARBOR_LOAD_BINARY');
  const scenarios = applyOverrides(opts.profile, opts);
  const runId = new Date().toISOString().replace(/[-:]/g, '').replace(/\..+/, '').replace('T', '-');
  const out = path.resolve(opts.out || path.join(os.homedir(), 'Projects', 'harbor-load', runId));
  fs.mkdirSync(path.join(out, 'scenarios'), { recursive: true });
  const versionRun = spawnSync(binary, ['--version'], { env: scrubEnv(), encoding: 'utf8', timeout: 15000 });
  const versionLines = (versionRun.stdout || '').split('\n').map((l) => l.trim())
    .filter((l) => l.startsWith('Harbor v') || l.startsWith('.NET '));
  const manifest = {
    runId,
    profile: opts.profile,
    binary,
    binaryVersion: versionLines.join(' | ') || 'unknown',
    node: process.version,
    platform: `${os.platform()} ${os.release()} ${os.arch()}`,
    cpus: os.cpus().length,
    startedAt: new Date().toISOString(),
    scenarios,
    options: { dotnetTrace: opts.dotnetTrace || null, timeoutSeconds: opts.timeoutSeconds ?? null },
  };
  writeJson(path.join(out, 'manifest.json'), manifest);
  console.log(`harbor-load: profile=${opts.profile} out=${out}`);
  console.log(`harbor-load: binary=${binary} (${manifest.binaryVersion})`);
  let failures = 0;
  const results = [];
  for (const scenario of scenarios) {
    const rounds = scenario.rounds || 1;
    for (let round = 1; round <= rounds; round++) {
      const scenarioDir = rounds > 1
        ? path.join(out, 'scenarios', scenario.name, `round-${round}`)
        : path.join(out, 'scenarios', scenario.name);
      const label = rounds > 1 ? `${scenario.name} r${round}` : scenario.name;
      process.stdout.write(`harbor-load: running ${label} ... `);
      const started = Date.now();
      let result;
      try {
        result = scenario.kind === 'daemon'
          ? await runDaemonScenario(scenario, round, scenarioDir, binary, opts)
          : await runAskScenario(scenario, round, scenarioDir, binary, opts, { runId });
      } catch (error) {
        failures++;
        console.log(`ERROR: ${error.message}`);
        writeJson(path.join(scenarioDir, 'scenario-result.json'), {
          name: scenario.name, kind: scenario.kind, round, scenario, dir: scenarioDir,
          error: String(error.message || error), exitOk: false, timedOut: false,
          expected: expectedFor(scenario),
        });
        continue;
      }
      result.elapsedMs = Date.now() - started;
      writeJson(path.join(scenarioDir, 'scenario-result.json'), result);
      results.push(result);
      if (!result.exitOk) failures++;
      const wall = result.kind === 'daemon' ? result.daemon?.serve?.wall_ms : Math.max(...result.clients.map((c) => c.wall_ms));
      const cpu = result.clients.reduce((sum, c) => sum + c.cpu_ms, 0) + (result.daemon?.serve?.cpu_ms || 0);
      const rss = Math.max(...result.clients.map((c) => c.peak_rss_kb), result.daemon?.serve?.peak_rss_kb || 0);
      console.log(`${result.exitOk ? 'ok' : 'FAIL'} wall=${Math.round(wall)}ms cpu=${Math.round(cpu)}ms rss=${Math.round(rss / 1024)}MB`);
      if (opts.cleanup) {
        try { fs.rmSync(result.work, { recursive: true, force: true }); } catch { /* best effort */ }
      }
    }
  }
  writeJson(path.join(out, 'results.json'), {
    runId, profile: opts.profile, finishedAt: new Date().toISOString(), failures,
    results: results.map((r) => ({
      name: r.name, kind: r.kind, round: r.round, dir: r.dir, exitOk: r.exitOk,
      timedOut: r.timedOut, elapsedMs: r.elapsedMs, expected: r.expected,
    })),
  });
  let checkExit = 0;
  if (opts.check) {
    const run = spawnSync(process.execPath, [ANALYZER, '--out', out, '--check'], { stdio: 'inherit' });
    checkExit = run.status === null ? 1 : run.status;
  }
  if (failures > 0 || checkExit !== 0) process.exit(1);
}

main().catch((error) => {
  console.error('harbor-load: fatal: ' + (error && error.stack ? error.stack : error));
  process.exit(2);
});
