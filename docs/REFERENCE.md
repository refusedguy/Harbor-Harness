# Reference

Contracts, catalogs, and inventories. Detail that moves fast lives with
the code it describes. This file is the map, plus the parts that are
stable enough to read without opening the tree.

Two normative records stay as their own files because a CI gate reads
them by path. [Event topology](./EVENT_TOPOLOGY.md) fences every publish
and subscribe line against the tree. [Event-bus sinks](./EVENT_BUS_SINKS.md)
enumerates the mandatory and optional sinks. Read those two for ordering,
delivery, and sink guarantees. This file links them and does not copy
them.

The plugin inventory snapshot is machine-readable:
`docs/PLUGIN_INVENTORY.json`. A gate compares it against the registries
and fails on drift. Read the JSON, not a prose copy of it.

## Builtin tools

Harbor ships 25 builtin tools, registered by the hosting tools catalog.
Each tool is a sealed class under the builtin tools project implementing
the shared tool contract. Hosts pick a tool set. The full set registers
all 25. The standard set omits the ten heavier tools: task, webfetch,
ripgrep, mcp, read_mcp_resource, mcp_prompt, session_read, session_steer,
plugin_manager, and ask_user_question. The desktop app uses the standard
set. Two tools also need a wired session store, or the catalog registers
23. The goal tool registers either way and says so when called without
one.

| # | Tool | Purpose |
|---|---|---|
| 1 | read | Stream text from a file with line numbers, or image metadata |
| 2 | write | Create or overwrite a file |
| 3 | edit | Find and replace inside an existing file |
| 4 | bash | Run a shell command |
| 5 | glob | Find files by name pattern |
| 6 | grep | Find files by content regex |
| 7 | ls | One-level directory listing with sizes and times |
| 8 | task | Delegate a sub-task to a sub-agent |
| 9 | webfetch | Fetch a URL as markdown, HTML stripped, code kept |
| 10 | patch | Apply a unified-diff patch atomically |
| 11 | notebook | Persistent per-session markdown notes |
| 12 | ripgrep | Fast content search through the rg binary, gitignore-aware |
| 13 | tree | ASCII directory tree, gitignore-aware |
| 14 | mcp | Bridge to a registered MCP server |
| 15 | skill | Load a skill body by name |
| 16 | read_mcp_resource | Read an MCP server resource by URI |
| 17 | mcp_prompt | Render an MCP server prompt by name |
| 18 | lsp | Language-server diagnostics, references, and definition |
| 19 | session_read | Inspect a peer session's status, outcome, and transcript |
| 20 | session_steer | Send a message or redirect to a peer session |
| 21 | harbor_inspect | Read-only catalog of what this runtime offers |
| 22 | plugin_manager | List installed plugins and propose install, remove, enable, disable |
| 23 | goal | Report the goal as complete, or blocked with a reason |
| 24 | ask_user_question | Ask the user a structured question and read the answer |
| 25 | spill_read | Read back a tool output that was too large to fit the context |

Per-tool argument schemas are pinned in
`src/Harbor.Tools.Builtin/Schemas/tool-schemas.sha256.json`. A schema
change updates the pin in the same commit. The pin gate fails otherwise.
Read the schema from the tool's own declaration, not from a copy here.

Choosing between near tools: grep searches content with a regex in the
product. ripgrep shells to the rg binary and respects gitignore. Prefer
ripgrep for tree-wide searches and grep for a known directory. read
streams a file. write replaces a whole file. edit replaces a span.
patch applies a diff atomically when several spans change together. The
task tool is the sub-agent delegator. It delegates with its own context
window and returns a summary. Use it for parallel exploration, not for
one-line lookups.

Building a builtin tool: declare a safety profile. Path for file tools.
Command for shell tools. Opaque only with a comment saying why the guard
cannot see the arguments. Register the tool in the hosting catalog. Add
the permission rule. Add tests. Update the schema pin when the schema is
new. The permission model derives its path and command policies from
those declarations, so a wrong profile is a security hole, not a style
issue. The notebook and mcp tools declare Path for exactly this reason.
MCP adapters declare Opaque because their arguments are provider-defined.

MCP integration: servers register through the MCP registry and their
tools surface through the mcp tool. A server that fails to start or list
tools shows up as an unknown tool at call time. Check the server first.
Structured error codes for tool failures are normative below.

## Result API inventory

The result library is pinned. Version 3.7.0 of the CSharpFunctionalExtensions
package is the ground truth the sweeps measure against. The inventory
that used to sit here, type by type, is folded as three facts:

- The pinned version and provenance are in the central package file. Read
  the version there, never from memory.
- The members most likely reinvented in this tree are the bind and map
  combinators, the ensure and tap steps, the try helpers, and the
  validation applicative. Grep for hand-written success checks before
  writing a new one. A hand-rolled chain that mirrors a library member is
  a finding in review.
- Library gotchas: the failure arm throws when unwrapped, so check first.
  The analyzer that guards adoption is adopted and pinned. Its rules fire
  in the build, not in review.

Re-derive the inventory from the package's shipped XML documentation and
the matching release tag when the pin moves. Do not extend this section
by hand. It will rot at the speed of the pin.

## Scopes: one implementation per scope

One process-wide registry serves one agent well. Several agents with
different needs (a read-only sandbox, a test fake provider, a dump tool
that must not touch sessions) need one implementation per scope. The
mechanism shipped for the LLM provider first. The session store and tool
registry are not scoped yet.

Resolution order: the scope's own registration wins, then the process
default. Declaring a scope names its substitutions in one place.
Substituting in a test replaces the provider through the scope, without
touching product composition. What scoping is not: it is not a second
DI container, and it does not scope services that have no per-agent
variance. The tests live with the provider scope implementation.

## Analyzers

Three layers of static analysis run over the tree.

1. Roslyn analyzers, pinned centrally, wired solution-wide and apps-only
   in the shared build props. Severities live in the editorconfig. The
   analyzer set includes style, correctness, performance, and
   async-correctness packs. Most findings fix in place. Baselines move
   only with a stated reason.
2. DI registration tests. Each composition-root test project builds the
   host and asserts every expected service resolves. A missing
   registration fails there with the service name, not at runtime.
3. Architecture tests. The suite enforces layering, contract freezes,
   and the semantic guards summarized in
   [Quality and guards](./QUALITY_AND_GUARDS.md).

The reference trimmer gate (unused project references) is documented in
[CI and gates](./CI_AND_GATES.md). Common violation fixes: a style rule
wants the named shape, not a suppression. Suppress at the narrowest
scope with a reason, or fix the code. Adding an analyzer means pinning
it centrally, wiring it in the shared props, baselining its new rules at
the ship severity, and proving the build stays at zero warnings. Test
projects carry the test framework's own analyzers. Warnings there are
fixed, not baselined, unless the rule cannot apply to tests.

## Writing an analyzer rule here

Where the file goes and what must be true of it:

- Text rules go to the Go gates. Type rules go to Roslyn. See
  [CI and gates](./CI_AND_GATES.md) for the split.
- A semantic rule resolves types. It never matches identifiers by
  spelling. Spelling is what renames break.
- The diagnostic names the file, the rule, and the fix. A message that
  cannot be acted on gets rewritten before merge.
- Severity is deliberate. Error for a rule that must never merge. Warning
  for a rule with a baseline and a burn-down.
- Non-vacuity is part of the rule. The rule ships with the planted
  violation that turns it red. A rule that has never fired is assumed
  broken.
- Checklist: location, resolution input, diagnostic shape, severity,
  positive control, baseline impact. All six in the same change.

## i18n string inventory

A dated inventory counted hardcoded user-visible strings and where the
shared catalogue lives. The catalogue home decision is preserved in the
ADR series under `docs/adr/`. Counts in the inventory were candidate
occurrences measured on its date, before dedupe. Extraction order starts
with high-traffic groups: shell chrome, prompts, error messages. The
culture audit found user-facing formatting that ignores the current
culture. Shipping a second locale and the missing-key fallback tests are
separate slices, not done by the inventory. Read the catalogue code for
the current state. The inventory's numbers are a baseline with a date,
not a current count.

## IDE integration patterns

Six editor integrations were compared: a Unix-socket IPC bridge, a
native fork, an ACP-speaking cloud editor, JetBrains' ACP and MCP modes,
a typed postMessage bridge, and a gRPC-streaming extension. Cross-cutting
findings:

- Every tool separates the agent core from the UI surface. The core
  publishes events. The surface subscribes. Harbor already does this.
  The missing piece was a typed IDE message contract.
- Diff display is native where the editor offers it. Terminal tools show
  diffs in chat. Harbor's opportunity is a diff provider abstraction
  with a terminal-native implementation first.
- Inline editing arrives in order: ghost text, then inline diff overlay,
  then multi-file composer.

Adoption status, stated plainly: the IDE client contract exists in the
abstractions and is frozen, but the bridge itself is deferred by owner
decision. The contract is deliberately unimplemented and pinned as
reserved by an architecture test. Do not add an adapter until the
deferral lifts. The existing IPC layer remains the transport abstraction
if that changes.

## Contract domains

Whether to cut the two contract roots into one assembly per type kind
was measured with a committed instrument. The verdict: do neither the
cut nor the narrowing yet. Both options grow the roots' radius (103
consuming projects becomes more, not fewer), because the roots' types are
one dependency knot. A cut inserts an assembly between the root and its
consumers instead of removing one. Narrowing has a real but small win
and still grows the radius.

The agreed order: build incrementality first, then re-measure with the
same instrument, then try at most one domain cut and measure before and
after. The cheapest clean cut names two types with two consumers each
and no crossing dependency. The full census, the per-domain table, and
the plan with its proof per step live in git history. The instrument
and its baseline are committed. Rerun them before reopening the
decision.

## Source generators

Three incremental generators serve the TUI and render pipeline. All are
opt-in: they fire only where their trigger attribute appears, and
hand-written code keeps compiling unchanged.

- The escape-code generator turns enum members annotated with the
  terminal-escape attribute into static classes with precomputed
  ECMA-48 sequences. No hand-written escape literals on the ANSI path.
- The renderer-adapter generator emits adapter metadata for renderer
  classes annotated with their backend id.
- The mood-frame generator replaces manual mood switches with generated
  dispatch over annotated enum members.

Adding a generator: write it in the codegen project as an incremental
generator. Define the trigger attribute in the contracts assembly.
Register the generator in its project file. Annotate the targets. Add
generator tests. Golden-frame regression covers the rendered output, so
a generator change that alters a frame fails a golden test, not a
screenshot review.

## DialogOverlay kind census

A measurement asked whether a state pattern had been replaced by a kind
enum with dozens of branch points. The premise was false. Nothing was
replaced. The branches are one dispatch shape, not dozens of decisions,
and every branch is reachable or guarded by the same key dispatch the
companion census measured. No behavioral bug came out of it: the one
suspicious row was a correct answer, not a defect. Nothing was
refactored on the strength of the count. The numbers in the census are a
dated measurement on its tree. Rederive them before citing them.

## OSC protocol matrix

The terminal protocol stack covers OSC sequences for inline images,
notifications, and links. Encoders live with the CellForge rendering
code. Capability detection probes the terminal. Wiring sits in the CLI
runner.

| Protocol | Direction | Component | Capability decision |
|---|---|---|---|
| OSC 1337 inline images | out | image encoder | probe, with an env override |
| OSC 777 notifications | out | notification encoder | probe, with an env override |
| OSC 8 hyperlinks | out | link encoder | terminal support flag |
| OSC 52 clipboard | out | clipboard writer | guarded by config |

Per-terminal compliance (kitty, iTerm2, Windows Terminal, xterm) differs
by sequence. Detection rules: probe first, env override second, default
off for sequences the terminal did not advertise. Paste sanitization
strips or escapes control sequences from pasted text before it reaches
the prompt, so a paste cannot inject escape sequences into the terminal.
The test matrix in the rendering tests proves each encoder and each
detection branch. Read the encoder tests for the current matrix. This
table names the protocols. It does not repeat the byte formats.

## Tool error codes (normative)

The section below is normative. Its codes are contract: spelling does not
change, and a policy may branch on them. The message beside a code is free
text.

> Status: normative for the current implementation. Every code named here is
> part of the contract: the spelling does not change, and a policy may branch
> on it. The message beside a code is free text and may be reworded at any
> time — that separation is the whole point of the feature.

A failed tool call used to be one boolean plus a line of text. Everything that
wanted to tell a timeout from a permission refusal from "no such tool" had to
parse that text, and the three places that did were each a failure point the
moment somebody reworded a message. Issue #1760 replaces the prose puzzle
with a **structured error**: a stable code next to the message.

### The shape

Two fields, side by side, on the tool result:

| Field | Type | What it is |
|---|---|---|
| `Output` | `string` | The message. The model reads it. |
| `ErrorInfo` | `ToolErrorInfo?` | The fact. A policy reads it. |

`ToolErrorInfo` carries three primitives:

- `Name` — the class-like label (`ToolTimeoutError`).
- `Code` — the stable machine code (`TOOL_TIMEOUT`).
- `Reason` — an optional detail (the deadline that fired, the exception
  message, the policy reason). Nothing branches on it.

`ErrorInfo` is a **separate typed field**, not a slot in `ToolResult.Metadata`:
`Metadata` is `object?`-typed, is excluded from MemoryPack, and is dropped by
both storage backends (#51). A code parked there would not survive a restart.
This record holds primitives only, so it serializes everywhere the result
itself does — JSONL, SQLite and MemoryPack alike.

### The invariant

**A failed tool result's text starts with its code.**

```
TOOL_TIMEOUT: Tool 'webfetch' timed out after 30s.
TOOL_PERMISSION_DENIED: Permission denied
TOOL_NOT_STARTED: tool 'read' was never started — the turn ended before it ran. The call had no effect and is safe to retry.
```

The text the model reads and the text the transcript stores are the same
string, so the model gets a code and not a trace, and a reader of a session
file later sees the same thing. `ToolResult.Failed` puts the code in front
once, so no producer has to remember to.

The structured field says the same thing in a form a program can compare:

```csharp
if (entry.ErrorInfo?.Code == ToolErrorCodes.Timeout) { /* ... */ }
```

### The vocabulary

Fourteen codes. `ToolErrorCodes.IsKnown` answers "does THIS build recognise
the code" — it is not a validity check, see "Unknown codes" below.

| Code | `Name` | What it means | Who produces it |
|---|---|---|---|
| `TOOL_ERROR` | `ToolError` | The tool reported a failure and did not classify it. The generic code. | The dispatcher, for a tool error with no code of its own |
| `TOOL_TIMEOUT` | `ToolTimeoutError` | The call's own deadline fired. | The dispatcher |
| `TOOL_ABORTED_BEFORE_DISPATCH` | `AbortError` | The call was never sent to the tool. It had no effect, so a retry is safe. | The dispatcher |
| `TOOL_NOT_STARTED` | `ToolNotStartedError` | The call never began (the turn closed first). It had no effect, so a retry is safe. | The turn runner |
| `TOOL_OUTCOME_UNKNOWN` | `ToolOutcomeUnknownError` | The call may have run and its outcome was never captured. A blind retry can apply it twice. | The transcript repair (#1751) |
| `TOOL_NOT_FOUND` | `ToolNotFoundError` | No such tool is registered, or the name is not a valid tool name. | The dispatcher |
| `TOOL_VALIDATION_FAILED` | `ToolValidationError` | The arguments failed the tool's own validation. The tool never ran. | The dispatcher |
| `TOOL_PERMISSION_DENIED` | `PermissionDeniedError` | The permission policy refused the call. A decision, not a malfunction. | The dispatcher |
| `TOOL_PERMISSION_FAILED` | `PermissionFailedError` | The permission subsystem itself failed, so nothing was decided. | The dispatcher |
| `TOOL_HOOK_DENIED` | `ToolHookDeniedError` | A user `PreToolUse` hook refused the call. | The dispatcher |
| `TOOL_CANCELLED` | `ToolCancelledError` | The run was cancelled while the call was in flight. | The dispatcher |
| `TOOL_ABANDONED` | `ToolAbandonedError` | The call outlived the accepted stop and was abandoned at the dispatch boundary. | The dispatcher |
| `TOOL_EXECUTION_FAILED` | `ToolExecutionError` | The tool threw. | The dispatcher |
| `TOOL_MALFORMED_ARGUMENTS` | `MalformedToolCallError` | The model emitted arguments that are not valid JSON. The tool never ran. | The turn runner |

`TOOL_NOT_STARTED` and `TOOL_OUTCOME_UNKNOWN` are the two codes #1751 already
owns; `ToolErrorCodes` names them rather than spelling them twice.

### Returning a coded error from a tool

A tool that knows why it failed says so, and the code travels with the result
into the transcript and into the model's context:

```csharp
public Task<ToolResult> ExecuteAsync(
    JsonElement args,
    ToolContext context,
    CancellationToken cancellationToken = default)
{
    if (!File.Exists(path))
    {
        return Task.FromResult(ToolResult.Failed(
            $"no such file: {path}",
            ToolErrorCodes.Create(ToolErrorCodes.NotFound, path)));
    }

    // ...
}
```

`ToolResult.Failed(detail, error)` takes the RAW detail and puts the code in
front of it. A tool that returns the plain `ToolResult.Error(text)` gets the
generic `TOOL_ERROR` code, and the dispatcher says that much and no more: it
does not guess WHY the tool failed.

The generic code is the honest label for a failure nobody classified. A
dispatcher that guessed "timeout" because the message said "timed out" would be
guessing — which is what the text-parsing callers did, and what the code
replaces.

### Unknown codes

A plugin may return a code this build has never heard of. That is not a
defect:

- the code is carried **verbatim** — it is not rewritten into a known one and
  not dropped;
- it reaches the model, and the text still leads with it;
- it survives storage;
- `ToolErrorCodes.IsKnown(code)` is `false`, which means "this build has no
  name and no policy for it", not "this code is invalid".

The name of an unknown code is `ToolError`; the shape of the record never
depends on the vocabulary.

### Per-tool budgets

A tool call used to have exactly ONE deadline, and it lived on the agent
(`AgentDefinition.ToolTimeoutSeconds`). Every tool in a turn shared that
number: a slow `webfetch` was cut off by the same budget a directory listing
never needed.

A tool may now declare its own budget:

```csharp
public int? TimeoutMs => null;   // null = "no opinion"
```

The precedence, decided in `ToolTimeouts.Resolve`:

1. the tool's own `TimeoutMs`, when it declares one;
2. otherwise the agent's common default (`ToolTimeoutSeconds`);
3. otherwise no deadline at all (the legacy unbounded behaviour).

A tool's own number wins because the agent's number is a default and the
tool's is a fact about the tool ("a network fetch takes seconds, a directory
listing takes milliseconds"). A default that overrode the specific value would
make the specific value pointless.

A non-positive budget is refused at registration (`ToolRegistry.Register`): a
zero budget would cancel the call before it started, and a negative one is a
typo that would otherwise read as "no deadline". The failure would otherwise
surface at RUN time as a mysterious instant cancellation, far from the
registration that caused it.

The budget covers the whole call — the permission gate included, exactly as
the agent-level deadline always has.

**No builtin tool declares a budget today.** The agent's common default
applies to all of them, which is the behaviour before #1760. A builtin should
adopt one when its own domain names a bound; a number invented here would be
a guess dressed as a fact.

### Reading an older session file

A session file written before the structured code existed carries no
`errorInfo` member at all. That is not a defect: the member is absent, and
the entry reads back with no code. An absent member is the honest reading of a
record that never carried one.

The one place where the old shape still matters is the **abandoned** mark. An
abandoned call used to be recognised by a marker substring in the message
text (`ToolCallLink.AbandonedOutputMarker`), and that is how a file written
before #1760 still reads as abandoned. A result that carries a code is
classified by the code; a result without one falls back to the marker.
`ToolCallLink.IsAbandoned` is the one place that decides.

### Where it lives

| What | Where |
|---|---|
| The record | `src/Harbor.Abstractions.Contracts/Models/ToolErrorInfo.cs` |
| The vocabulary | `src/Harbor.Abstractions.Contracts/Models/ToolErrorCodes.cs` |
| The result fields | `src/Harbor.Abstractions.Contracts/Models/Messages.cs` |
| The dispatcher's codes | `src/Harbor.AgentRuntime/Agents/ToolDispatcher.cs`, `src/Harbor.AgentRuntime/Agents/ToolRetryPolicy.cs` |
| The budget | `src/Harbor.Abstractions/Tools/ITool.cs`, `src/Harbor.Abstractions/Tools/ToolTimeouts.cs` |
| The storage round-trip | `src/Harbor.Storage.Jsonl/JsonlMessageCodec.cs`, `src/Harbor.Storage.Jsonl/JsonlLineParser.cs` |
