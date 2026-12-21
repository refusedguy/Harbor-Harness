#!/usr/bin/env node
// tools/load/fake-provider.mjs -- deterministic offline OpenAI-compatible provider for E2E load tests.
//
// Usage:
//   node tools/load/fake-provider.mjs [options]
//     --port N                  Bind port (default 0 = ephemeral). Always binds 127.0.0.1 only.
//     --port-file PATH          Write {"port":N} here once listening (default: print one JSON line).
//     --stats PATH              Write request stats JSON on stop.
//     --tool-turns N            Tool-call turns for a plain conversation (default 12).
//     --batch N                 Tool calls emitted per plain turn (default 1).
//     --tool-plan basic|large|mixed   Tool args pool (default basic).
//     --subagents N             Background task calls spawned by a parentTasks conversation (default 4).
//     --sub-turns N             Tool turns for a subagent conversation (default 3).
//     --sub-batch N             Tool calls per subagent turn (default 2).
//     --parent-turns N          Parent tool turns after task spawn (default 12).
//     --parent-batch N          Tool calls per parent turn (default 2).
//     --chunk-delay-ms N        Delay between streamed text deltas (default 0).
//     --model ID                Model id advertised by /models and responses (default harbor-1).
//     --help                    Show this help.
//
// Conversation routing uses the first CONV_* token found in the request body:
//   CONV_PLAIN_*          scripted tool batches then a final text answer
//   CONV_PARENT_TASKS_*   spawns N background task tool calls, then parent tool turns, then final text
//   CONV_PARENT_FG_*      spawns one foreground task tool call, then parent tool turns, then final text
//   CONV_SUB_*            subagent tool turns then final text
//
// Everything is localhost, deterministic, and needs no API key. Exit codes: 0 normal/help, 1 bind/config error.

import http from 'node:http';
import fs from 'node:fs';

function usage() {
  const text = fs.readFileSync(new URL(import.meta.url), 'utf8');
  const lines = text.split('\n').filter((line) => line.startsWith('//')).slice(0, 27);
  for (const line of lines) console.log(line.replace(/^\/\/ ?/, ''));
}

function parseArgs(argv) {
  const opts = {
    port: 0,
    portFile: '',
    stats: '',
    toolTurns: 12,
    batch: 1,
    toolPlan: 'basic',
    subagents: 4,
    subTurns: 3,
    subBatch: 2,
    parentTurns: 12,
    parentBatch: 2,
    chunkDelayMs: 0,
    model: 'harbor-1',
  };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    const next = () => {
      if (i + 1 >= argv.length) throw new Error(`missing value for ${arg}`);
      return argv[++i];
    };
    switch (arg) {
      case '--help':
      case '-h':
        usage();
        process.exit(0);
        break;
      case '--port': opts.port = Number(next()); break;
      case '--port-file': opts.portFile = next(); break;
      case '--stats': opts.stats = next(); break;
      case '--tool-turns': opts.toolTurns = Number(next()); break;
      case '--batch': opts.batch = Number(next()); break;
      case '--tool-plan': opts.toolPlan = next(); break;
      case '--subagents': opts.subagents = Number(next()); break;
      case '--sub-turns': opts.subTurns = Number(next()); break;
      case '--sub-batch': opts.subBatch = Number(next()); break;
      case '--parent-turns': opts.parentTurns = Number(next()); break;
      case '--parent-batch': opts.parentBatch = Number(next()); break;
      case '--chunk-delay-ms': opts.chunkDelayMs = Number(next()); break;
      case '--model': opts.model = next(); break;
      default:
        throw new Error(`unknown option: ${arg}`);
    }
  }
  if (!['basic', 'large', 'mixed'].includes(opts.toolPlan)) {
    throw new Error('--tool-plan must be basic, large, or mixed');
  }
  for (const key of ['port', 'toolTurns', 'batch', 'subagents', 'subTurns', 'subBatch', 'parentTurns', 'parentBatch', 'chunkDelayMs']) {
    if (!Number.isFinite(opts[key]) || opts[key] < 0) throw new Error(`invalid numeric option ${key}`);
  }
  opts.batch = Math.max(1, opts.batch);
  opts.subBatch = Math.max(1, opts.subBatch);
  opts.parentBatch = Math.max(1, opts.parentBatch);
  opts.toolPlan = opts.toolPlan;
  return opts;
}

let opts;
try {
  opts = parseArgs(process.argv.slice(2));
} catch (e) {
  console.error('fake-provider: ' + e.message);
  process.exit(1);
}

const basicTools = [
  ['read', '{"path":"fixture-a.txt"}'],
  ['ls', '{"path":"."}'],
  ['glob', '{"pattern":"*.txt"}'],
  ['grep', '{"pattern":"alpha","include":"*.txt"}'],
  ['read', '{"path":"fixture-b.txt"}'],
  ['glob', '{"pattern":"*.txt","path":"."}'],
  ['read', '{"path":"fixture-a.txt","offset":2,"limit":5}'],
  ['grep', '{"pattern":"line","include":"*.txt"}'],
];
const largeTools = [
  ['read', '{"path":"big/large.txt","offset":1,"limit":1200}'],
  ['read', '{"path":"big/large.txt","offset":200,"limit":400}'],
  ['grep', '{"pattern":"needle","include":"big/large.txt"}'],
  ['glob', '{"pattern":"*.txt"}'],
];
const mixedTools = [
  ['read', '{"path":"fixture-a.txt"}'],
  ['bash', '{"command":"cat fixture-a.txt"}'],
  ['ls', '{"path":"."}'],
  ['grep', '{"pattern":"alpha","include":"*.txt"}'],
  ['write', null],
  ['read', '{"path":"fixture-b.txt"}'],
  ['glob', '{"pattern":"*.txt"}'],
  ['read', '{"path":"fixture-a.txt","offset":1,"limit":3}'],
];

const serverStart = Number(process.hrtime.bigint() / 1000000n);
let requestIndex = 0;
const stats = [];
const convTurns = new Map();

function nowMs() { return Number(process.hrtime.bigint() / 1000000n) - serverStart; }

function sse(res, payload) {
  res.write('data: ' + JSON.stringify(payload) + '\n\n');
}

function headerChunk(choices) {
  return {
    id: 'chatcmpl-load',
    object: 'chat.completion.chunk',
    created: 0,
    model: opts.model,
    choices,
  };
}

function usageAndDone(res) {
  sse(res, {
    id: 'chatcmpl-load',
    object: 'chat.completion.chunk',
    created: 0,
    model: opts.model,
    choices: [],
    usage: { prompt_tokens: 100, completion_tokens: 40, total_tokens: 140 },
  });
  res.write('data: [DONE]\n\n');
}

function textReply(res, text, delayMs) {
  for (let i = 0; i < text.length; i += 64) {
    const delta = text.slice(i, i + 64);
    sse(res, headerChunk([{ index: 0, delta: { content: delta }, finish_reason: null }]));
    if (delayMs > 0) {
      setTimeout(() => finishText(res, text, i + 64, delayMs), delayMs);
      return;
    }
  }
  finishText(res, text, text.length, delayMs);
}

function finishText(res, text, nextIndex, delayMs) {
  if (nextIndex < text.length) {
    // Delayed path: emit one more chunk per timer tick.
    const delta = text.slice(nextIndex, nextIndex + 64);
    sse(res, headerChunk([{ index: 0, delta: { content: delta }, finish_reason: null }]));
    if (nextIndex + 64 < text.length) {
      setTimeout(() => finishText(res, text, nextIndex + 64, delayMs), delayMs);
      return;
    }
  }
  sse(res, headerChunk([{ index: 0, delta: { content: '' }, finish_reason: 'stop' }]));
  usageAndDone(res);
}

function toolReply(res, calls, tag) {
  for (let idx = 0; idx < calls.length; idx++) {
    const call = calls[idx];
    const id = `call_${tag}_${requestIndex}_${idx}`.replace(/[^A-Za-z0-9_]/g, '_');
    sse(res, headerChunk([{
      index: idx,
      delta: {
        tool_calls: [{
          index: idx,
          id,
          type: 'function',
          function: { name: call[0], arguments: call[1] },
        }],
      },
      finish_reason: null,
    }]));
  }
  sse(res, headerChunk([{ index: 0, delta: { content: '' }, finish_reason: 'tool_calls' }]));
  usageAndDone(res);
}

function pickTools(turn, n, key) {
  const pool = opts.toolPlan === 'large' ? largeTools : opts.toolPlan === 'mixed' ? mixedTools : basicTools;
  const calls = [];
  for (let i = 0; i < n; i++) {
    let entry = pool[(turn * n + i) % pool.length];
    if (entry[0] === 'write') {
      const path = `src/out-${key}-${turn}-${i}.txt`.replace(/[^A-Za-z0-9_/.-]/g, '_');
      const content = `written by fake workload ${key} turn ${turn} item ${i}\n` + 'x'.repeat(2048);
      entry = ['write', JSON.stringify({ path, content })];
    }
    calls.push(entry);
  }
  return calls;
}

function conversationKeyFromBody(body) {
  const idx = body.indexOf(Buffer.from('CONV_'));
  if (idx < 0) return 'fallback_' + requestIndex;
  let end = idx;
  while (end < body.length && end < idx + 128) {
    const b = body[end];
    const isAlnum = (b >= 48 && b <= 57) || (b >= 65 && b <= 90) || (b >= 97 && b <= 122) || b === 95 || b === 45;
    if (!isAlnum) break;
    end++;
  }
  return body.toString('utf8', idx, end);
}

const server = http.createServer((req, res) => {
  if (req.method === 'GET' && (req.url === '/models' || req.url === '/v1/models')) {
    const payload = JSON.stringify({ object: 'list', data: [{ id: opts.model, object: 'model' }] });
    res.writeHead(200, { 'Content-Type': 'application/json', 'Content-Length': Buffer.byteLength(payload) });
    res.end(payload);
    return;
  }
  if (req.method === 'POST' && (req.url === '/chat/completions' || req.url === '/v1/chat/completions')) {
    const chunks = [];
    req.on('data', (c) => chunks.push(c));
    req.on('end', () => {
      const body = Buffer.concat(chunks);
      const idx = requestIndex++;
      const key = conversationKeyFromBody(body);
      const turn = convTurns.get(key) || 0;
      convTurns.set(key, turn + 1);

      res.writeHead(200, {
        'Content-Type': 'text/event-stream',
        'Cache-Control': 'no-cache',
        'Connection': 'keep-alive',
      });

      let mode = 'text';
      let calls = [];
      if (key.includes('CONV_PARENT_TASKS')) {
        if (turn === 0) {
          mode = 'spawn-tasks';
          for (let i = 0; i < opts.subagents; i++) {
            const prompt = `CONV_SUB_${key.slice('CONV_PARENT_TASKS'.length)}_${i} Read fixture-a.txt and report back briefly.`;
            calls.push(['task', JSON.stringify({ agent: 'explore', prompt, background: true })]);
          }
          toolReply(res, calls, `${key}_${turn}`);
        } else if (turn <= opts.parentTurns) {
          mode = 'tool';
          calls = pickTools(turn, opts.parentBatch, key);
          toolReply(res, calls, `${key}_${turn}`);
        } else {
          textReply(res, 'Parent orchestrator complete after background subagent reports.', opts.chunkDelayMs);
        }
      } else if (key.includes('CONV_PARENT_FG')) {
        if (turn === 0) {
          mode = 'spawn-task-fg';
          const prompt = `CONV_SUB_${key.slice('CONV_PARENT_FG'.length)}_FG Read fixture-a.txt and report back briefly.`;
          toolReply(res, [['task', JSON.stringify({ agent: 'explore', prompt, background: false })]], `${key}_${turn}`);
        } else if (turn <= opts.parentTurns) {
          mode = 'tool';
          calls = pickTools(turn, opts.parentBatch, key);
          toolReply(res, calls, `${key}_${turn}`);
        } else {
          textReply(res, 'Parent completed after foreground subagent report.', opts.chunkDelayMs);
        }
      } else if (key.includes('CONV_SUB')) {
        if (turn < opts.subTurns) {
          mode = 'sub-tool';
          calls = pickTools(turn, opts.subBatch, key);
          toolReply(res, calls, `${key}_${turn}`);
        } else {
          textReply(res, `Subagent ${key} finished exploration and returned a concise report.`, opts.chunkDelayMs);
        }
      } else {
        if (turn < opts.toolTurns) {
          mode = 'tool';
          calls = pickTools(turn, opts.batch, key);
          toolReply(res, calls, `${key}_${turn}`);
        } else {
          textReply(res, 'Deterministic offline workload complete. All tool results were processed and the agent loop finished normally.', opts.chunkDelayMs);
        }
      }

      stats.push({ idx, at: nowMs(), bytes: body.length, key, turn, mode, tools: calls.length });
      res.end();
    });
    return;
  }
  res.writeHead(404, { 'Content-Type': 'text/plain' });
  res.end('not found');
});

function writeStats() {
  if (!opts.stats) return;
  try { fs.writeFileSync(opts.stats, JSON.stringify(stats)); } catch { /* best effort */ }
}

server.on('error', (err) => {
  console.error('fake-provider: ' + err.message);
  process.exit(1);
});

server.listen(opts.port, '127.0.0.1', () => {
  const actual = server.address().port;
  if (opts.portFile) fs.writeFileSync(opts.portFile, JSON.stringify({ port: actual }));
  else process.stdout.write(JSON.stringify({ port: actual }) + '\n');
});

function shutdown() {
  writeStats();
  server.close(() => process.exit(0));
  setTimeout(() => process.exit(0), 200).unref();
}
process.on('SIGTERM', shutdown);
process.on('SIGINT', shutdown);
