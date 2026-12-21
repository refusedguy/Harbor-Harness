#!/usr/bin/env node
// tools/load/analyze.mjs -- summarize and check artifacts written by harbor-load.mjs.
//
// Usage:
//   node tools/load/analyze.mjs --out <artifact-dir> [--check] [--help]
//
// Reads every scenarios/**/scenario-result.json plus the run's Harbor logs,
// flight-recorder traces, session JSONL, spill files and fake-provider stats.
// Prints a per-scenario table and an anomalies section.
//
// FAIL criteria (--check exit 1, machine-independent invariants only):
//   - scenario error, nonzero client exit, timeout, or missing result files
//   - provider request count / conversation key count differs from the deterministic script
//   - session or flight-recorder trace count differs from the expected count
//   - subagent session count differs from expected (or a subagent ended in Error/Aborted)
//   - malformed JSONL in a session or trace file
//   - any ERROR-level line in Harbor's per-run log files
//   - daemon scenario did not report listening or ipc-smoke did not pass
//
// REPORT-ONLY (never fails a run):
//   - wall, CPU, RSS/HWM, thread counts, request bytes, log/trace/session sizes,
//     turn/tool/LLM duration averages/p95, warnings, retries (shown as anomalies when nonzero),
//     concurrency interleaving ratio, daemon idle CPU/RSS.
// No absolute time/memory threshold is a condition of success: shared CI runners
// and dev boxes vary too much. Compare runs with the same profile and binary.

import fs from 'node:fs';
import path from 'node:path';

function usage() {
  const text = fs.readFileSync(new URL(import.meta.url), 'utf8');
  const lines = text.split('\n').filter((line) => line.startsWith('//')).slice(0, 30);
  for (const line of lines) console.log(line.replace(/^\/\/ ?/, ''));
}

function parseArgs(argv) {
  const opts = { out: '', check: false };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    if (a === '--help' || a === '-h') { usage(); process.exit(0); }
    else if (a === '--check') opts.check = true;
    else if (a === '--out') { if (++i >= argv.length) { console.error('missing --out value'); process.exit(2); } opts.out = argv[i]; }
    else { console.error('analyze: unknown option ' + a); process.exit(2); }
  }
  if (!opts.out) { console.error('analyze: --out DIR is required'); usage(); process.exit(2); }
  return opts;
}

function walkDirs(dir, out = []) {
  let entries = [];
  try { entries = fs.readdirSync(dir, { withFileTypes: true }); } catch { return out; }
  for (const entry of entries) {
    if (!entry.isDirectory()) continue;
    const full = path.join(dir, entry.name);
    out.push(full);
    walkDirs(full, out);
  }
  return out;
}

function walkFiles(dir, predicate, out = []) {
  let entries = [];
  try { entries = fs.readdirSync(dir, { withFileTypes: true }); } catch { return out; }
  for (const entry of entries) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) walkFiles(full, predicate, out);
    else if (predicate(full)) out.push(full);
  }
  return out;
}

function readJson(file, fallback = null) {
  try { return JSON.parse(fs.readFileSync(file, 'utf8')); } catch { return fallback; }
}

function pct(values, p) {
  if (!values.length) return 0;
  const sorted = [...values].sort((a, b) => a - b);
  const idx = Math.min(sorted.length - 1, Math.floor((sorted.length - 1) * p));
  return sorted[idx];
}

function avg(values) {
  if (!values.length) return 0;
  return values.reduce((a, b) => a + b, 0) / values.length;
}

function fmt(n, digits = 0) {
  if (n === null || n === undefined || !Number.isFinite(n)) return '-';
  return Number(n).toFixed(digits);
}

function analyzeScenario(file) {
  const result = readJson(file);
  const dir = path.dirname(file);
  const failures = [];
  const anomalies = [];
  if (!result) return { dir, failures: [`unreadable ${file}`], anomalies: [], metrics: null };
  if (result.error) failures.push(`scenario error: ${result.error}`);

  const clients = result.clients || [];
  if (result.kind === 'ask') {
    if (!clients.length) failures.push('no client metrics');
    for (const c of clients) {
      if (c.error) failures.push(`client ${c.index}: spawn error ${c.error}`);
      if (c.timedOut) failures.push(`client ${c.index}: timed out`);
      if (c.exit !== 0) failures.push(`client ${c.index}: exit ${c.exit} signal ${c.signal}`);
    }
  } else if (result.kind === 'daemon') {
    const c = clients[0];
    if (!c) failures.push('daemon: missing ipc-smoke client metrics');
    else {
      if (c.timedOut) failures.push('daemon ipc-smoke client timed out');
      if (c.exit !== 0) failures.push(`daemon ipc-smoke client exit ${c.exit}`);
      const outFile = c.prefix + '.out';
      let out = '';
      try { out = fs.readFileSync(outFile, 'utf8'); } catch { /* checked below */ }
      if (!out.includes('registered provider no-network branch passed')) failures.push('daemon ipc-smoke did not report passing');
    }
    let serveOut = '';
    try { serveOut = fs.readFileSync(result.daemon?.outPath || path.join(dir, 'serve.out'), 'utf8'); } catch { /* checked below */ }
    if (!serveOut.includes('daemon listening')) failures.push('daemon did not report listening');
    if (!result.daemon?.idle) failures.push('daemon idle sample missing');
  }

  const serverStats = result.server?.statsPath && fs.existsSync(result.server.statsPath)
    ? readJson(result.server.statsPath, [])
    : null;
  const expected = result.expected || {};
  let reqCount = 0, keyCount = 0, reqBytes = 0, reqMax = 0, reqSpan = 0, keySwitches = 0;
  if (result.kind === 'ask') {
    if (!Array.isArray(serverStats)) {
      failures.push('provider stats missing');
    } else {
      reqCount = serverStats.length;
      const keys = new Set();
      reqSpan = serverStats.length ? serverStats[serverStats.length - 1].at - serverStats[0].at : 0;
      for (let i = 0; i < serverStats.length; i++) {
        const s = serverStats[i];
        keys.add(s.key);
        reqBytes += s.bytes || 0;
        reqMax = Math.max(reqMax, s.bytes || 0);
        if (i > 0 && serverStats[i].key !== serverStats[i - 1].key) keySwitches++;
      }
      keyCount = keys.size;
      if (expected.requests !== undefined && reqCount !== expected.requests) failures.push(`provider requests ${reqCount} != expected ${expected.requests}`);
      if (expected.keys !== undefined && keyCount !== expected.keys) failures.push(`provider conversation keys ${keyCount} != expected ${expected.keys}`);
    }
  } else if (Array.isArray(serverStats)) {
    reqCount = serverStats.length;
    if (expected.requests !== undefined && reqCount !== expected.requests) failures.push(`provider requests ${reqCount} != expected ${expected.requests}`);
  }

  const homes = result.homes || [];
  const logFiles = [];
  const traceFiles = [];
  const sessionFiles = [];
  const spillFiles = [];
  for (const home of homes) {
    const harbor = path.join(home, '.harbor');
    logFiles.push(...walkFiles(path.join(harbor, 'logs'), (f) => f.endsWith('.log')));
    traceFiles.push(...walkFiles(path.join(harbor, 'traces'), (f) => f.endsWith('.jsonl')));
    sessionFiles.push(...walkFiles(path.join(harbor, 'sessions'), (f) => f.endsWith('.jsonl')));
    spillFiles.push(...walkFiles(path.join(harbor, 'spill'), () => true));
  }

  let logBytes = 0, logLines = 0, warnLines = 0, errorLines = 0;
  const errorSamples = [];
  for (const file of logFiles) {
    const text = fs.readFileSync(file, 'utf8');
    logBytes += text.length;
    const lines = text.split('\n');
    logLines += lines.length;
    for (const line of lines) {
      if (/\[(ERRO|ERROR|FTL|FATAL)\]/i.test(line)) {
        errorLines++;
        if (errorSamples.length < 3) errorSamples.push(path.basename(file) + ': ' + line.slice(0, 160));
      } else if (/\[(WARN|WARNING)\]/i.test(line)) {
        warnLines++;
      }
    }
  }
  if (errorLines > 0) {
    failures.push(`ERROR log lines: ${errorLines}`);
    for (const s of errorSamples) anomalies.push(s);
  }
  if (warnLines > 0) anomalies.push(`WARN log lines: ${warnLines}`);

  let traceLines = 0, traceInvalid = 0, traceBytes = 0, llmRetries = 0, toolFailures = 0, permNonAllow = 0, llmNon200 = 0;
  const llmDurations = [], toolDurations = [], turnDurations = [];
  for (const file of traceFiles) {
    const raw = fs.readFileSync(file, 'utf8');
    traceBytes += raw.length;
    for (const line of raw.split('\n')) {
      if (!line.trim()) continue;
      let e;
      try { e = JSON.parse(line); } catch { traceInvalid++; continue; }
      traceLines++;
      if (e.kind === 'llm') {
        llmDurations.push(e.duration_ms || 0);
        llmRetries += e.retries || 0;
        if (e.http_status !== undefined && e.http_status !== 200) llmNon200++;
      } else if (e.kind === 'tool') {
        toolDurations.push(e.duration_ms || 0);
        if (e.outcome && e.outcome !== 'ok') toolFailures++;
      } else if (e.kind === 'turn') {
        turnDurations.push(e.duration_ms || 0);
      } else if (e.kind === 'permission') {
        if (e.decision && e.decision !== 'allow') permNonAllow++;
      }
    }
  }
  if (traceInvalid > 0) failures.push(`malformed trace JSONL lines: ${traceInvalid}`);
  if (result.kind === 'ask' && expected.traces !== undefined && traceFiles.length !== expected.traces) {
    failures.push(`trace files ${traceFiles.length} != expected ${expected.traces}`);
  }
  if (llmRetries > 0) anomalies.push(`LLM retries: ${llmRetries}`);
  if (llmNon200 > 0) anomalies.push(`LLM non-200 responses: ${llmNon200}`);
  if (toolFailures > 0) anomalies.push(`tool results non-ok: ${toolFailures}`);
  if (permNonAllow > 0) anomalies.push(`permission non-allow decisions: ${permNonAllow}`);

  let sessionCount = 0, sessionBytes = 0, sessionInvalid = 0, messageCount = 0, operationCount = 0;
  let subagentSessions = 0, subagentBadStatus = 0, sessionErrors = 0;
  for (const file of sessionFiles) {
    sessionCount++;
    const raw = fs.readFileSync(file, 'utf8');
    sessionBytes += raw.length;
    const lines = raw.split('\n').filter((l) => l.trim());
    for (let i = 0; i < lines.length; i++) {
      let e;
      try { e = JSON.parse(lines[i]); } catch { sessionInvalid++; continue; }
      if (i === 0 && e.type === 'session') {
        const parent = e.parentSessionId;
        if (parent) {
          subagentSessions++;
          if (e.status === 'Error' || e.status === 'Aborted' || e.status === 3 || e.status === 4) subagentBadStatus++;
        }
      }
      if (e.type === 'message') messageCount++;
      else if (e.type === 'operation') operationCount++;
    }
  }
  if (sessionInvalid > 0) failures.push(`malformed session JSONL lines: ${sessionInvalid}`);
  if (result.kind === 'ask' && expected.sessions !== undefined && sessionCount !== expected.sessions) {
    failures.push(`session files ${sessionCount} != expected ${expected.sessions}`);
  }
  if (result.kind === 'ask' && expected.subagents !== undefined && subagentSessions !== expected.subagents) {
    failures.push(`subagent sessions ${subagentSessions} != expected ${expected.subagents}`);
  }
  if (subagentBadStatus > 0) failures.push(`subagent sessions in Error/Aborted status: ${subagentBadStatus}`);

  let spillBytes = 0;
  for (const file of spillFiles) {
    try { spillBytes += fs.statSync(file).size; } catch { /* ignore */ }
  }

  const wallMs = result.kind === 'daemon'
    ? (result.daemon?.serve?.wall_ms || 0)
    : (clients.length ? Math.max(...clients.map((c) => c.wall_ms || 0)) : 0);
  const cpuMs = clients.reduce((sum, c) => sum + (c.cpu_ms || 0), 0) + (result.daemon?.serve?.cpu_ms || 0);
  const rssKb = Math.max(...clients.map((c) => c.peak_rss_kb || 0), result.daemon?.serve?.peak_rss_kb || 0);
  const hwmKb = Math.max(...clients.map((c) => c.peak_hwm_kb || 0), result.daemon?.serve?.peak_hwm_kb || 0);
  const threads = Math.max(...clients.map((c) => c.peak_threads || 0), result.daemon?.serve?.peak_threads || 0);
  const interleave = reqCount > 1 ? keySwitches / (reqCount - 1) : 0;

  return {
    dir,
    name: result.name,
    round: result.round,
    kind: result.kind,
    expected,
    failures,
    anomalies,
    metrics: {
      wallMs,
      elapsedMs: result.elapsedMs,
      cpuMs,
      rssMb: rssKb / 1024,
      hwmMb: hwmKb / 1024,
      threads,
      reqCount,
      keyCount,
      reqMb: reqBytes / 1048576,
      reqMaxKb: reqMax / 1024,
      reqSpanMs: reqSpan,
      interleave,
      sessions: sessionCount,
      subagents: subagentSessions,
      messages: messageCount,
      operations: operationCount,
      traces: traceFiles.length,
      traceLines,
      traceKb: traceBytes / 1024,
      sessionKb: sessionBytes / 1024,
      logBytes,
      logLines,
      warnLines,
      errorLines,
      spillMb: spillBytes / 1048576,
      llmAvg: avg(llmDurations),
      llmP95: pct(llmDurations, 0.95),
      toolAvg: avg(toolDurations),
      toolP95: pct(toolDurations, 0.95),
      turnAvg: avg(turnDurations),
      turnP95: pct(turnDurations, 0.95),
      turnMax: pct(turnDurations, 1),
      daemonIdle: result.daemon?.idle || null,
    },
  };
}

function main() {
  const opts = parseArgs(process.argv.slice(2));
  const scenariosRoot = path.join(opts.out, 'scenarios');
  if (!fs.existsSync(scenariosRoot)) {
    console.error(`analyze: no scenarios directory under ${opts.out}`);
    process.exit(2);
  }
  const dirs = walkDirs(scenariosRoot);
  const resultFiles = [];
  for (const d of dirs) {
    const f = path.join(d, 'scenario-result.json');
    if (fs.existsSync(f)) resultFiles.push(f);
  }
  resultFiles.sort();
  if (!resultFiles.length) {
    console.error(`analyze: no scenario-result.json files under ${scenariosRoot}`);
    process.exit(2);
  }
  const analyses = resultFiles.map(analyzeScenario);
  const manifest = readJson(path.join(opts.out, 'manifest.json'), {});

  console.log(`# Harbor load report — ${manifest.profile || path.basename(opts.out)} (${manifest.binaryVersion || 'unknown binary'})`);
  console.log(`out: ${opts.out}`);
  console.log('');
  console.log('| scenario | wall ms | cpu ms | rss MB | hwm MB | thr | req | req MB | req max KB | sessions | subagents | traces | log KB | warn/err | spill MB | turn avg/p95 ms | tool avg/p95 ms | llm avg/p95 ms |');
  console.log('|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|');
  for (const a of analyses) {
    const m = a.metrics;
    console.log(`| ${a.name}${a.round > 1 ? ' r' + a.round : ''} | ${fmt(m.wallMs)} | ${fmt(m.cpuMs)} | ${fmt(m.rssMb, 1)} | ${fmt(m.hwmMb, 1)} | ${fmt(m.threads)} | ${m.reqCount} | ${fmt(m.reqMb, 2)} | ${fmt(m.reqMaxKb)} | ${m.sessions} | ${m.subagents} | ${m.traces}/${m.traceLines} | ${fmt(m.logBytes / 1024, 1)} | ${m.warnLines}/${m.errorLines} | ${fmt(m.spillMb, 2)} | ${fmt(m.turnAvg, 2)}/${fmt(m.turnP95, 2)} | ${fmt(m.toolAvg, 2)}/${fmt(m.toolP95, 2)} | ${fmt(m.llmAvg, 2)}/${fmt(m.llmP95, 2)} |`);
  }
  console.log('');
  console.log('Report-only notes:');
  for (const a of analyses) {
    const m = a.metrics;
    const notes = [];
    notes.push(`keys=${m.keyCount}/${a.expected.keys ?? '-'} interleave=${fmt(m.interleave * 100, 0)}%`);
    if (m.reqSpanMs) notes.push(`req span=${fmt(m.reqSpanMs)}ms`);
    if (m.messages || m.operations) notes.push(`messages=${m.messages} operations=${m.operations}`);
    if (m.turnMax) notes.push(`turn max=${fmt(m.turnMax, 1)}ms`);
    if (m.daemonIdle) notes.push(`daemon idle cpu=${fmt(m.daemonIdle.cpu_ms, 1)}ms over ${fmt(m.daemonIdle.wall_ms)}ms rss=${fmt(m.daemonIdle.peak_rss_kb / 1024, 1)}MB thr=${m.daemonIdle.peak_threads}`);
    notes.push(`trace=${fmt(m.traceKb, 1)}KB session=${fmt(m.sessionKb, 1)}KB log=${fmt(m.logBytes / 1024, 1)}KB`);
    console.log(`- ${a.name}${a.round > 1 ? ' r' + a.round : ''}: ${notes.join('; ')}`);
  }
  const allAnomalies = [];
  for (const a of analyses) for (const x of a.anomalies) allAnomalies.push(`${a.name}: ${x}`);
  console.log('');
  console.log('Anomalies (report-only unless also listed as failures):');
  if (!allAnomalies.length) console.log('- none');
  else for (const line of allAnomalies) console.log('- ' + line);

  const allFailures = [];
  for (const a of analyses) for (const x of a.failures) allFailures.push(`${a.name}: ${x}`);
  console.log('');
  console.log('Invariant checks (fail criteria):');
  if (!allFailures.length) console.log('- PASS: all scenario exit/timeout/count/JSONL/log checks passed');
  else for (const line of allFailures) console.log('- FAIL: ' + line);
  if (opts.check && allFailures.length > 0) process.exit(1);
}

main();
