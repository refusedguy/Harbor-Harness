# Demo GIFs — generation and intentional updates

The README leads with four animated GIFs of the real W16 **CellForge** shell.
They are not hand-made and they are not committed by hand: the `demo-gifs`
workflow ([`.github/workflows/demo.yml`](../.github/workflows/demo.yml)) runs
four VHS tapes that present deterministic real-shell storyboards
(`demo/storyboards.py`) through `harbor ui-debug --present`, normalises each
capture against the scene's exact frame schedule, checks the result against a
numeric baseline manifest, and publishes the assets to the workflow-owned
`demo-gifs/regenerate` branch. The workflow opens or updates a PR when its token
allows it; otherwise a tracking issue and `tools/open-demo-gifs-pr.sh` carry the
same branch and commit.

This document is the maintainer guide for **updating them on purpose**. It exists
because "a regenerated GIF appeared in a commit" is ambiguous: it can mean a
renderer change landed, or it can mean somebody re-recorded bytes with nothing
behind them. Those two situations want opposite responses, and the second one has
already cost this repository a rollback.

> **Scope.** This is about the demo GIFs in `assets/demo/`. The *golden baselines*
> (`*.golden.txt`, `*.verified.*`) are a different pipeline with a different
> regeneration route — see
> [`.github/workflows/goldens.yml`](../.github/workflows/goldens.yml) and
> [DEVELOPMENT.md](DEVELOPMENT.md). The two share a lesson and nothing else, so
> they are not merged in this document.

## The four GIFs and where they land

Each tape runs `demo/run-scene.sh <scene> cellforge`, which unsets every
`*_API_KEY` before `harbor ui-debug <prepared-scenario> --present` paints the
real W16 shell into the alternate screen. No API key, LLM or network is involved;
the scenario uses the mock `demo/harbor-1` model identity and deterministic
fixtures only.

| Tape | GIF | Real-shell storyboard | README slot |
|---|---|---|---|
| [`demo/hero.tape`](../demo/hero.tape) | `assets/demo/hero-compressed.gif` | `hero`: animated welcome stage → workspace shell (sessions sidebar, context rail, composer) → typed prompt → streamed markdown → edit tool card → bash approval gate → settled | full-width lead image |
| [`demo/markdown.tape`](../demo/markdown.tape) | `assets/demo/markdown-compressed.gif` | `markdown`: streaming markdown answer (heading, list, code, table) + docked Diff Preview panel resized live | left cell of the two-up row |
| [`demo/approval.tape`](../demo/approval.tape) | `assets/demo/approval-compressed.gif` | `approval`: running bash card → permission gate → approve → test result → streamed summary | right cell of the same two-up row |
| [`demo/plain.tape`](../demo/plain.tape) | `assets/demo/plain-compressed.gif` | `plain`: top-strip preset with open tabs and context rail, grouped Ctrl+P palette search, Settings (Appearance/Panels), full-page Diagnostics panel, context breakdown and model picker | left cell of the row below |

All four tapes drive the production **CellForge** screen stack
(`ChatScreen`, `LayoutTree`, `ScreenSession`, `UiStore`, panel registry,
overlays, settings, welcome stage) through `harbor ui-debug --present`. No
`--demo` scaffold is painted and no LLM, network or API key is involved; the
storyboard feeds deterministic state events into the same widgets the
interactive TUI uses. The historical `plain-compressed.gif` filename is kept
for asset-path compatibility; its content is the real shell in the top-strip
preset, not the old line renderer.

`demo/prepare-storyboards.sh` renders each scene headlessly once to coalesce
consecutive identical frames into an exact schedule
(`assets/demo/storyboard/<scene>.schedule.json`, gitignored scratch).
`run-scene.sh` then presents the prepared scenario into the alternate screen
with no pipe between it and the tty. Each scheduled motion frame advances
synthetic time by 33 ms and occupies one 30 fps GIF frame; static screens are
one painted frame with a multi-frame hold. Wall-clock holds only let VHS sample
each painted screen; they never decide GIF timing.

**Frames are scratch, never deliverables.** `TuiDemoRecorder` writes
`assets/demo/frames/<scene>/`, and that directory is gitignored
([`.gitignore`](../.gitignore)). Do not commit it, do not regenerate it as a
deliverable, and do not treat its absence from a commit as something lost.

### State coverage: what each GIF promises and who checks it

The table above lists the four GIFs and their README slots. It does not say which
states each GIF must show, or who checks them. The table below does. The first two
columns come from the README alt text and the tape headers, and those are the
source of truth. When a scene changes, update the matching row in the same commit
that changes the tape or the README.

| GIF | Promised state | Where the promise is recorded | Who checks |
|---|---|---|---|
| `hero` | Animated W16 welcome stage (scene, water, particles, docked mascot) with real motion | header of `demo/hero.tape`; `scene_hero` in `demo/storyboards.py` | Human; schedule count + VHS screen sequence |
| `hero` | Workspace shell: sessions sidebar, right context rail, composer, tabs/tab strip per preset | tape header; storyboard | Human |
| `hero` | Typed prompt, streaming markdown with code block, edit tool card with diff, bash approval gate, settled result | tape header; storyboard | Human |
| `markdown` | Real shell streaming markdown (heading, list, code, table) and docked Diff Preview panel resized live | README alt text; `demo/markdown.tape` | Human |
| `approval` | Running bash card, `ApprovalGateView` held for reading, approve decision, tool result, streamed summary | README alt text; `demo/approval.tape` | Human |
| `plain` | Top-strip tabs + context rail, grouped Ctrl+P palette search, Settings Appearance/Panels, full-page Diagnostics panel, context breakdown, model picker | README alt text; `demo/plain.tape` | Human |
| all four | The same distinct screens in the same order on two passes | `tools/gates/demo-repro/` | Machine, CI runs `reproducibility=true` when dispatched |
| all four | Recording screens match the scene schedule; frame count, duration and size inside the baseline envelope | `assets/demo/storyboard/*.schedule.json`; `assets/demo/baseline.json` | Machine: normalize fails on schedule mismatch; CI drift gate |

The machine checks are narrower than the table suggests. The `demo-repro`
reproducibility mode records each tape twice and checks that the two passes agree
on the number of distinct screens, on each screen pairwise within a dithering
tolerance, and on the settled final screen. That is a check on the reproducibility
of the screen sequence. It is not a check on semantic coverage. No name in the
"Promised state" column is asserted by a gate. If the approval card disappeared
from a GIF while size, frame count and duration stayed inside their budgets, the
drift gate would still pass. The same gap is listed under
[Known gaps](#known-gaps).

Coverage today is complete inside the declared demo corpus and partial outside it:

- 4 of 4 README slots are recorded.
- 3 of 3 scripted scenes have a tape: `hero`, `markdown` and `approval`.
- 2 of 3 TUI modes are recorded. `--tui cellforge` and `--tui plain` have tapes.
  `--tui ansi` is accepted by `harbor demo` but no tape records it. The combined
  `--scene all` run also exists in the command and is not used for any GIF.

The four tapes do not cover states outside the demo command, such as deny and
interactive ask at the permission gate, compaction, sessions, plugin hosting, MCP,
diff view, the file tree or the Avalonia desktop. Those need their own recordings
and are out of scope here.

## Measured shape of the four GIFs

The recording envelope is pinned in
[`demo/toolchain.lock`](../demo/toolchain.lock): **30 fps**, **1620×940**
(exactly 140×40 terminal cells at JetBrains Mono 17 with 24 px padding), and a
hard ceiling of **432 frames** (14.4 s) per GIF. GIF stores delays in
centiseconds, so 30 fps frames carry alternating 3 cs (33.3 ms) and 4 cs
(40 ms) delays whose mean is the pinned cadence; `demo-repro measure` reports
the delay set and the exact duration.

Every committed GIF is re-paced from the visual screen sequence of its VHS
capture against the scene schedule, not from wall-clock capture timing. That
is what makes a motion recording deterministic: a 33 ms synthetic animation
step becomes one GIF frame, a static hold becomes a scheduled run of identical
frames, and VHS only has to capture each painted screen at least once. The
schedule also collapses consecutive frames whose rendered grid is identical
(e.g. typing a trailing space or a markdown chunk that the stream buffer has
not revealed yet), so the schedule length always equals the number of visual
screens in the capture; normalize fails loudly when they disagree.

The concrete bytes, frames, duration, `uniqueFrames` and content hashes of the
committed artifacts live in
[`assets/demo/baseline.json`](../assets/demo/baseline.json) and are reported by
`harbor-gates demo-repro report --dir assets/demo`. The size envelope remains
`baseline +20 %` and the 5 MiB absolute budget per GIF; the four scenes are
kept under the 432-frame ceiling by trimming static holds, not motion frames.
A recording with real motion has fewer repeated frames than the old stepwise
scaffold recordings (the old 12 fps scenes repeated a screen for roughly 92 %
of frames); the 30 fps scenes intentionally include sustained runs of unique
frames during welcome animation, typing, streaming and palette search.

Size cannot be pinned the way frame count can. The encoder's 256-colour
palette, `stats_mode=diff` and Bayer dither 3 are set in
`tools/gates/demo-repro/`, and the recorded bytes still vary slightly run to
run for identical pixels. That is why the gate checks only `+20 %` and 5 MiB
and why there is no byte-size ratchet.

To inspect one GIF's shape, ask the compiled gate — it is the single GIF
reader, so the Python checks delegate to it:

```bash
for name in hero markdown approval plain; do
  tools/bin/harbor-gates-linux-x64 demo-repro measure \
    --input assets/demo/${name}-compressed.gif
done

# Cross-check the raster and frame timing.
ffprobe -v error -select_streams v:0 \
  -show_entries stream=width,height,nb_frames,r_frame_rate,avg_frame_rate,duration \
  -of default=noprint_wrappers=1 assets/demo/hero-compressed.gif
```

`measure` prints `bytes`, `width`, `height`, `frames`, `durationMs`, `delays`,
`uniqueFrames`, `fileSha256` and `framesSha256` as JSON.

## What an "intentional update" actually is

This is the question the document exists to answer, so it is worth stating in a
form that cannot be misread. There are two cases, and they are **not** variants
of one situation:

- **Case A — the pixels were supposed to move.** You changed something that
  decides what the recorder draws: a renderer under `src/Harbor.Tui.**`, UI
  framework or app code under `src/Harbor.Ui*/**`, the
  terminal abstractions, the `harbor demo` command, a tape, the scrubber, the
  toolchain pins, or the frame pacer. The new GIF is **required**, and a red
  drift gate is the **correct signal** — it is the gate telling you the artifact
  it polices moved. Do not "fix" it by relaxing the gate.

- **Case B — the pixels moved with nothing behind them.** Only the GIF (or only
  `baseline.json`) changed. Nothing that can affect a recording changed with it,
  so the new bytes came from a machine or a moment, not from the repository.
  This is the case that is expensive: because `assets/demo/*.gif` are binaries,
  a merge that carries them conflicts, and the regenerated output has to be
  thrown away and re-recorded.

The trap is that case A and case B look **identical in a diff** — both are "a
GIF got bigger". What separates them is not the artifact, it is the *other* files
in the same commit. That is why the question is asked as a procedure and not as a
rule of thumb:

> **Case A holds if and only if the commit carries at least one recording input
> that changed.** A commit carrying GIFs and nothing else is case B, whatever its
> message says.

Two corollaries that are easy to get wrong:

- **A red drift gate is not a request for a re-record.** On a push run the
  workflow records, gates and then commits back by itself; a maintainer who sees
  the red is looking at a gate that has already told the truth.
- **`baseline.json` is not a golden image.** It is a *numeric* reference — byte
  size, frame count, duration and a content-hash rollup — not a set of expected
  pixels. Nothing compares the GIF against it for visual equality, so re-recording
  the manifest never "confirms" a change was correct. Re-recording it is how you
  declare a change intentional, and it is a reviewed act, not a cleanup.

One fact to keep in mind while reading a gate report: **the manifest and the
committed artifacts are separate things, and they drift apart.** At the time of
writing, three of the four committed GIFs
(`hero`, `markdown`, `approval`) no longer match the `bytes`/`fileSha256` their
[`baseline.json`](../assets/demo/baseline.json) records; only `plain` does. That
is the expected consequence of a green push run — the gate passes, the GIFs are
committed, and the manifest is left alone because `record_baseline` defaults to
`false`. So "the manifest is behind the GIFs" is the normal state, and it is not
by itself evidence of a regression.

This is worth stating twice because it is the single easiest thing to get wrong,
and it was nearly got wrong in the other direction while writing
`harbor-gates demo-repro check-manifest`. A check that requires the manifest to match
the committed GIFs sounds like the obvious missing gate. It is not: it would fail on
the documented happy path, on every green run that commits GIFs without
re-recording the manifest. What *can* be required is that the manifest is
well-formed — that every comparison the gate is about to make is defined at all.
See [What the drift gate compares](#what-the-drift-gate-compares).

## The procedure

Prerequisite for case A: your change must be a **recording input**. If it is not
in the list below, it cannot move the GIFs, and the trigger filter will not fire
for it either.

1. **Classify the commit before touching anything.** Run
   `git show --stat HEAD` (or `git diff --stat <base>...HEAD`) and ask the case-A
   question above. GIF bytes plus no recording input → stop, you are in case B.
2. **Change the input, not the artifact.** Edit the tape, the renderer, or the
   `harbor demo` code. Never hand-edit a `.gif`, and never commit a `.gif` that
   your commit does not explain.
3. **Let the workflow regenerate.** Merge to `dev`. If the change is on the
   trigger surface the `demo-gifs` workflow prepares the real-shell storyboards
   (`demo/prepare-storyboards.sh`), records all four tapes, normalises them
   against their schedules, gates the result, commits the GIFs with the subject
   `chore(demo): regenerate README GIFs [skip ci]`, pushes them to the
   workflow-owned `demo-gifs/regenerate` branch and opens or updates a pull
   request from that branch against `dev`. **Merge that pull request** — the
   GIFs never arrive in your working tree, and a direct push to `dev` is
   rejected by the branch ruleset. When the token is not allowed to open a pull
   request, the run records the same branch and commit in a tracking issue
   instead, and nothing is dropped silently; a maintainer can open the same PR
   with `tools/open-demo-gifs-pr.sh` without changing repository settings.
4. **Read the step summary before you read the diff.** The
   `Drift gate (size / frames / duration vs baseline)` step prints one table row
   per GIF and an explicit verdict list. That table is the evidence; the GIF bytes
   are not reviewable.
5. **If a GIF legitimately changed, re-record the manifest — deliberately:**

   ```bash
   gh workflow run demo.yml -f record_baseline=true
   ```

   This forces `enforce=false` for that run, so it can never both bless a change
   and pass on it; it refuses to write a partial manifest (all four GIFs must be
   present). The rewritten `baseline.json` is published on the same
   `demo-gifs/regenerate` branch and arrives through its pull request. A large
   intentional recording change (for example the real-shell 30 fps storyboards,
   which change raster, frame count, duration and size at once) needs this
   dispatch once after the recording-input PR merges; the ordinary push run
   correctly refuses to bless it silently.
6. **Say what you did in the PR**, using the two axes a reviewer cannot otherwise
   recover from a diff: which recording input changed, and which GIFs moved and by
   how much.

### A PR should not carry regenerated GIFs

This is the rule whose absence caused a real rollback. `demo-gifs` **deliberately
does not run on pull requests** — the workflow's own header says so, and gives the
reason: the run costs 8–14 minutes and its artifacts were never inspected in
review. Regeneration happens *after* merge, on the `dev` push.

So if your PR carries `assets/demo/*.gif`, the merge triggers a regeneration that
rediscovers the same change and rebases onto your GIFs. Those are binaries; Git
cannot merge them; the workflow aborts the rebase and the job goes red. Re-running
does not help, and force-pushing over the other side is explicitly not something
the workflow will do.

The one historical exception is PR #639, which changed the tapes, the toolchain
and the demo command *and* carried the regenerated GIFs in the same commit. That
works when the change set and its recording move together, which is exactly the
case-A shape — but it is a bulk migration, not a routine. For an ordinary
renderer change, merge to `dev` and let the workflow do it; the regenerated
assets land through the pull request the workflow opens from
`demo-gifs/regenerate`.

**This rule is now a gate, not prose.** `ci.yml` lists `assets/demo/**` in its
`push` `paths-ignore`, so a merge that carries nothing but a GIF never starts
the heavy lane, and the `dotnet` path filter does not cover `assets/demo/**`
either — the rule was stated in three documents and enforced by none. The
`pr-no-gifs` job in [`demo.yml`](../.github/workflows/demo.yml) now runs on any
`pull_request` touching `assets/demo/**` and fails it outright. It reads the PR's
own file list (`git diff --name-only "$BASE_SHA" HEAD -- assets/demo/`, at
`fetch-depth: 0`) and fails loudly if the diff cannot be computed, rather than
reporting a PR it did not look at. The one allowance is a same-repository pull
request whose head is the workflow-owned `demo-gifs/regenerate` branch — the
recorder's own output, and nothing else.

It is a `pull_request` trigger rather than another push path on purpose. The
recorder commits `assets/demo/` on every successful re-record, so adding the path
to `push` would make each run retrigger the next one; `[skip ci]` in its commit
subject is what prevents that today, and a suppression marker is a poor thing to
build a loop-prevention guarantee on when a trigger exists that cannot loop.

It checks **that** the recorded assets are untouched, not whether they are *good*.
Judging the pixels is the drift gate's job, on the merge.

### Trigger surface

| Fires on | Value |
|---|---|
| Branches | `dev`, `master` |
| `src/Harbor.Tui.**` | renderer changes |
| `src/Harbor.Ui*/**` | generic UI library and future Harbor UI app changes that move rendered pixels |
| `src/Harbor.Terminal.Abstractions/**` | view/VM contract changes |
| `apps/Harbor.App.Cli/**` | the `harbor demo` command |
| `demo/**` | tapes, the scrubber, the installer, the toolchain pins |
| `harbor-gates demo-repro` | the frame pacer the gate measures |
| `.github/workflows/demo.yml` | the workflow itself |

Two throttle layers sit in front of the recording. A `concurrency` group
(`demo-gifs-dev`, `cancel-in-progress`) keeps two runs from overlapping, and a
`gate` job skips the whole run when the last successful `dev` run finished less
than an hour ago. Manual dispatch always proceeds — the throttle is there because
merge velocity, not because a dispatch should be silently dropped.

The trigger list is not maintained by hand. `demo/**` and `tools/gates/demo-repro/**`
were added by #427 because they were missing, and
[`DemoGifTriggerSurfaceTests`](../tests/Harbor.Architecture.Tests/DemoGifTriggerSurfaceTests.cs)
pins the coverage: every recording input must be matched by `on.push.paths`. The
failure mode it prevents is silent — an uncovered input lands on `dev` with no
workflow run, no gate and no red job, so case A quietly becomes case B.

## What the drift gate compares

[`assets/demo/baseline.json`](../assets/demo/baseline.json) records, per GIF:
byte size, dimensions, frame count, total duration, `uniqueFrames`, a whole-file
`fileSha256`, and `framesSha256` (a sha256 over every per-frame LZW payload
digest, in frame order). The gate walks the new GIF's block structure with a
stdlib reader — no decoder, no extra package.

| Check | Verdict | Default threshold |
|---|---|---|
| Size above baseline | **fail** | `+20 %` (`size_threshold_pct`) |
| Size above the absolute budget | **fail** | 5 MiB |
| Frames lost | **fail** | any negative delta |
| Duration changed | **fail** | `±1000 ms` (`duration_tolerance_ms`) |
| Size grew, or frame count / duration moved under the limits | warn | — |
| No baseline entry for a GIF | warn ("new") | — |
| Missing or unreadable GIF, missing or unreadable manifest | **fail** | — |

**Both sides of every comparison are fresh.** `actual` is the GIF this run just
recorded; `baseline` is the manifest. No step compares a committed
`assets/demo/*.gif` against `baseline.json`, and none can: `Normalise frame pacing`
writes each fresh capture over the checked-out
`assets/demo/<name>-compressed.gif`, so by the time the gate runs, the workspace
copy *is* the recording. A `ℹ️ content` verdict therefore says "today's recording
differs from the last recording a human accepted" — which is what makes step 5 of
the procedure the right response — and **not** "the shipped GIF no longer matches
the manifest". The committed bytes are not an input to anything the gate
computes, so their divergence from `baseline.json` (the three-of-four drift
described under *What an "intentional update" actually is*) is outside every
verdict in the table. Treating it as a verdict is what turns a manifest that is
merely behind into a manifest that looks corrupt.

### What is reproducible, and what is not

The table above reads as though every field in the manifest were a number to
threshold. Measured over the **25 `demo-gifs` runs on `dev` from 2026-09-30 to
2026-10-01**, with one unchanged tape recorded 25 times, they split cleanly:

| Field | Distinct values in 25 runs | Verdict |
|---|---|---|
| `frames`, `durationMs` | `markdown` 204/17000 in 25/25, `approval` 264/22000 in 25/25, `plain` 132/11000 in 25/25, `hero` **bimodal**: 204/17000 in 23/25, 216/18000 in 2/25 | a constant of the toolchain — the only reproducible group |
| `bytes` | `hero` **22** distinct (287 428–303 650, a 5.64 % spread), `markdown` 19, `approval` 24, `plain` 3 | **not reproducible** |
| `framesSha256` | `hero` **23** distinct, `markdown` 19, `approval` 24, `plain` 3 | **not reproducible** |

Same input, same runner, same pinned toolchain, different bytes every time: the
encoder is not deterministic even though the pixels are. Two consequences, and they
are the reason this issue could not be closed by adding a threshold:

- **A size/quality drift gate on `bytes` would measure the encoder.** The +20 %
  limit happens to sit above the 5.64 % observed spread, so it does not fire on
  noise today — but the number it is comparing is not a property of the renderer,
  and widening it to catch a real regression would first have to swallow the noise.
- **`framesSha256` in the manifest is an identity for one accepted render, never an
  expectation for the next.** That is why the gate *enforces* frames and duration
  and only *reports* the hashes, and why "record-twice" exists as a separate opt-in
  (`reproducibility=true`) rather than as the gate's premise.

### The manifest was stale, and that is why every run was red

Measured on `dev` from 2026-12-20 (14 failing runs plus the post-glowup
run `50626012768` on `ac0a30de`): `approval` recorded 324 frames /
27000 ms in 15/15 runs against a manifest entry of 312/26000, `hero`
recorded its modal 192/16000 in 11/14 runs and 204/17000 in 3/14, and
`markdown` and `plain` stayed constant. One screen run in the
normalised output is 6 frames at 12 fps, which is 500 ms, so both
deltas are exactly two screen runs. The gate failed on any negative
frame delta and on a duration change outside ±500 ms, so the stale
`approval` entry turned every run red, and a red run skips the commit
step, so the README GIFs could not refresh either.

The repair is to re-record the manifest from one real render (run
`50626012768`, all four entries) rather than hand-assembling fields,
and to widen the duration tolerance to 1000 ms for the separate hero
cause: an extra transient screen enters the raw capture on some runs
and the normaliser holds it for a full screen run. A lost screen
still fails on the frames check, which allows no negative delta at
all, so a truncated recording cannot pass on the wider tolerance.
Do not widen the tolerance further to hide a stale entry; a red drift
gate on a stale manifest is the gate telling the truth about a
reference that has not been re-declared since the recorder's output
moved. The standing way to re-record remains:

```bash
gh workflow run demo.yml -f record_baseline=true
```

### What *is* gated about the manifest

`harbor-gates demo-repro check-manifest` runs as its own step in the workflow
(`if: always()`), and it is deliberately **not** an equality check against the
committed GIFs — see above. It asserts that each comparison the drift gate is about
to make is *defined*:

| Manifest defect | What the drift gate does without this check |
|---|---|
| `gifs` map empty, or an entry dropped | every GIF becomes "no baseline" — a warning, and the run reads clean |
| `frames` / `bytes` / `durationMs` absent | `KeyError` — the step dies on a traceback, not a finding |
| `framesSha256` absent | reports "content changed" on **every** run, always |
| a digest that is not 64 lowercase hex chars | never matches anything, silently |
| `path` not in the tree | nothing to open |
| a non-positive or non-integer count | arithmetic or a percentage on a string |

Content-hash equality is reported in the table, not gated. Two dispatch inputs
change the posture, and both are logged into the step summary, so the run's mode
is always visible:

```bash
gh workflow run demo.yml                     # enforce (default)
gh workflow run demo.yml -f enforce=false    # annotate drift, never block
gh workflow run demo.yml -f record_baseline=true   # rewrite the manifest, report-only
gh workflow run demo.yml -f reproducibility=true   # record every tape twice, compare
```

## When the drift gate fails unexpectedly

Work down this list in order. Do not start by relaxing a threshold.

1. **Ask which case you are in.** An unexpected fail on a push you did not intend
   to re-record is the gate working. If the run was triggered by a merge, expect
   it.
2. **Prove the recording is reproducible** — this is the one check that separates
   "pixels changed" from "the machine was different today":

   ```bash
   gh workflow run demo.yml -f reproducibility=true
   ```

   It records every tape twice in the same job and fails unless the two passes
   agree on the frame envelope, every screen and the settled final screen. A
   failure here means the toolchain is not pinned tightly enough — go to step 4 —
   and **not** that the GIF needs re-recording.
3. **Confirm the toolchain pins are intact**
   ([`demo/toolchain.lock`](../demo/toolchain.lock)): vhs `2.0.1`, ttyd `1.7.7`,
   JetBrains Mono `2.304`, ffmpeg `7.0.2`, each with a sha256.
   [`demo/install-toolchain.sh`](../demo/install-toolchain.sh) verifies every
   download and fails if `fc-match "JetBrains Mono"` does not resolve to the pinned
   family. A font bump reflows every tape, and it is the single most common cause
   of an unexplained uniform size change across all four GIFs. The pinned ffmpeg
   version is printed into the step summary and recorded in the manifest, so a
   toolchain bump shows up as visible provenance rather than as silent byte drift.
4. **Bisect the tape.** Each tape's trailing `Sleep` has to cover the whole
   storyboard run (hero currently sleeps 42 s; the other tapes sleep 36/22/22 s,
   and the CLI keeps the alternate screen held past the tape end). A tail that is too short does not
   merely look worse — the recorder stops mid-scene and the GIF is silently
   missing most of its output, which the gate sees as **lost frames** and
   correctly fails. Note that a shortened tail also moves the duration, so one
   fault produces two findings.
5. **Check the frame budget.** The scene schedule's frame sum is checked against
   `GIF_FRAMES=432` (hard ceiling) and the GIF is encoded at `GIF_FPS=30`; the
   fallback state/tail holds are `GIF_STATE_FRAMES=6` / `GIF_TAIL_FRAMES=60`. A
   scene that outgrows the ceiling fails loudly instead of being silently
   truncated.
6. **Only now** decide whether the gate's thresholds are wrong. Change them in the
   dispatch invocation or in the workflow defaults, and say which in the PR — a
   threshold raised to make a specific failure disappear is indistinguishable, six
   months later, from a threshold that was always too tight.

## When there are many goldens at once

The scenario: one merge legitimately moves all four GIFs, or a toolchain bump
moves every tape. The procedure does not change, only the batching.

- **Do not hand-commit sixteen regenerated binaries.** Let one push run produce
  them; they arrive as a single `chore(demo): regenerate README GIFs [skip ci]`
  commit.
- **Judge the *set*, not the files.** If all four moved together and you changed
  something global (the font pin, the pacer, the demo command), that is one
  change with four manifestations. If only some moved, you have two unrelated
  causes and have not finished diagnosing yet — go back to the bisect list.
- **Re-record the manifest once, not four times.** One
  `gh workflow run demo.yml -f record_baseline=true` rewrites all four entries and
  refuses a partial write. Four separate dispatches can interleave and leave the
  manifest describing a recording that never existed.
- **Expect the throttle.** A burst of merges inside an hour means later pushes are
  skipped, not that the run failed. If you need one now, dispatch manually — the
  gate job lets dispatch through unconditionally.

## How not to hide a regression

The temptation is always the same three moves. All three convert a caught problem
into an uncaught one, and the last one is the worst because it also destroys the
evidence.

- **Do not `-f enforce=false` a run you did not understand.** The relaxation is
  recorded in the step summary, but a relaxed run that nobody reads is a gate that
  looks present and does nothing. If you relax it, say so in the PR with the
  reason.
- **Do not re-record `baseline.json` to silence a failure you have not explained.**
  `record_baseline=true` forces report-only, so it cannot fail — which is exactly
  why it must never be the first thing you reach for. Re-baseline *after* the
  change is understood and deliberate, and put it in the same PR as the input that
  justifies it.
- **Do not widen a threshold to accommodate one recording.** `+20 %` and
  `±1000 ms` are budgets for the whole set. A change that needs a bigger budget is
  a change that wants a look.
- **Do not force-push a recording over someone else's.** The workflow will not, by
  design: it rebases, and on a conflict it aborts and fails the job so a human
  decides. A green run that means "I threw the regenerated output away" is worse
  than a red run, because it reads as success and leaves the README stale with
  nothing recording that anyone noticed.
- **Do not "fix" a red guard by deleting its subject.** The trigger-coverage guard
  enumerates the recording inputs from the tree rather than from a list kept next
  to itself, precisely so it cannot be made green by editing the list.

## Troubleshooting

| Symptom | Cause | Where to look |
|---|---|---|
| Missing GIF, gate fails | the tape did not produce a capture | the `Record … demo GIF` step; `Output` in the tape |
| `lost frames` | the tape's final `Sleep` is shorter than the run | `DEMO_TAPE_TAIL_SECONDS` in the toolchain lock |
| All four GIFs grew | font or ffmpeg moved | `demo/toolchain.lock`; `fc-match "JetBrains Mono"` in the install step |
| One GIF grew, others flat | that tape's scene outgrew its budget | the `Normalise frame pacing` step's table; `GIF_FRAMES` |
| Wrong renderer in the output | the tape passes the wrong backend | `run-scene.sh <scene> <backend>` inside the tape |
| Blank or frozen frames | CellForge path broken — no pipe may sit between it and the tty, or the storyboard schedule/sequence diverged | the tape header comment and `run-scene.sh`; do not add scrubbing to the CellForge tapes |
| `has N visual screens but the schedule ... lists M` | a storyboard frame was dropped, an unexpected screen entered the capture, or the dry-render coalescing is stale | run `demo/prepare-storyboards.sh <scene>` against the same CLI build, then re-record |
| `missing assets/demo/storyboard/...` | tapes were run before preparing the real-shell storyboards | `demo/prepare-storyboards.sh` (or `demo/prepare-storyboards.sh <scene>`) |
| Actions could not open the PR (`not permitted to create or approve pull requests`) | repository Actions PR permission is off | run `tools/open-demo-gifs-pr.sh` with a maintainer token, or enable "Allow GitHub Actions to create and approve pull requests" |
| `could not publish regenerated GIFs to demo-gifs/regenerate after 5 attempts` | five lost races against the workflow-owned branch | re-run; if it persists, the commit conflicts on the binaries |
| `rebase onto origin/… conflicts` | two GIF changes raced | a human resolves; re-record rather than force-pushing |
| Job skipped with `Last success … (<1h) — throttled` | the hourly throttle | wait, or `gh workflow run demo.yml` |

## Command reference

```bash
# CI — the normal route: merge to dev and let the workflow regenerate.
gh workflow run demo.yml
gh workflow run demo.yml -f enforce=false            # annotate only
gh workflow run demo.yml -f record_baseline=true     # rewrite baseline.json
gh workflow run demo.yml -f reproducibility=true     # record twice and compare

# Local — record one tape by hand. Requires the pinned toolchain.
demo/install-toolchain.sh
demo/prepare-storyboards.sh hero
vhs demo/hero.tape
tools/bin/harbor-gates-linux-x64 demo-repro normalize \
  --input assets/demo/hero-raw.gif \
  --output assets/demo/hero-compressed.gif \
  --schedule assets/demo/storyboard/hero.schedule.json
tools/bin/harbor-gates-linux-x64 demo-repro report --dir assets/demo

# Local — is baseline.json well-formed enough for the drift gate to mean
# anything? Does NOT assert it matches the committed GIFs: record_baseline
# defaults to false, so the manifest is expected to lag the artifacts.
tools/bin/harbor-gates-linux-x64 demo-repro check-manifest

# Local — the in-process recorder behind HARBOR_DEMO=1. Needs a PTY plus
# ffmpeg; writes assets/demo/frames/<scene>/, which is gitignored scratch.
HARBOR_DEMO=1 dotnet run --project tests/Harbor.Tui.E2E.Tests -c Release
```

> **Not verified here.** The `HARBOR_DEMO=1` invocation is transcribed from
> [`TuiDemoRecorderTests.cs`](../tests/Harbor.Tui.E2E.Tests/TuiDemoRecorderTests.cs),
> whose doc comment still documents it as `dotnet test`. This repository's own
> guidance is that every suite runs as a plain executable via
> `dotnet run --project …`, and that `dotnet test` is not used because no CI job
> runs it — see
> [CONTRIBUTING.md §Why not `dotnet test`](../CONTRIBUTING.md#why-not-dotnet-test)
> for what is actually known and what is not. The `dotnet run` form is what that
> guidance implies; the two are not reconciled here because doing so means
> changing a test project, which is outside this document. Use the `vhs` route
> above — it is what CI runs and what
> [`demo/hero.tape`](../demo/hero.tape) documents as the local equivalent.

## Known gaps

Stated rather than hidden, because a guide that claims more than it can deliver
is worse than a short one.

- **There is no PR-time A/B *verdict*, and building one is not obviously worth
  it.** The discriminating guard — "a PR that changes a GIF without changing a
  recording input is case B" — needs the changed-file list relative to the base
  ref. That list *is* now obtainable: `pr-no-gifs` checks out at `fetch-depth: 0`
  and runs `git diff --name-only "$BASE_SHA" HEAD` in a shell job. What is not
  built is the A/B distinction itself, because the repository's rule is the
  blanket one — no recorded asset in a PR, no exceptions to classify — and the
  only commit that ever needed the exception is #639. A discriminator would
  therefore permit a shape (GIF + recording input in one PR) that the prose does
  not permit, and would have to be maintained against a bulk-migration exception
  that has not recurred in 29 recorder commits. The static half — the trigger
  surface — is what makes case A detectable at all, and
  [`DemoGifTriggerSurfaceTests`](../tests/Harbor.Architecture.Tests/DemoGifTriggerSurfaceTests.cs)
  pins it. Note the asymmetry: `DemoGifTriggerSurfaceTests` still declines to
  compute the changed-file list *in-process*, because a TUnit job checks out at
  depth 1; the shell job above is where depth can be chosen.
- **The baseline must be re-recorded after a large intentional recording change.**
  The real-shell 30 fps storyboards change raster (1620×940), frame schedules,
  duration and size at once, so the first push run after the recording-input PR
  merges correctly fails the drift gate instead of silently blessing the new
  artifacts. The repair is one deliberate dispatch:
  `gh workflow run demo.yml -f record_baseline=true`. That publishes the new
  `baseline.json` and all four GIFs to `demo-gifs/regenerate`; when the workflow
  token cannot open the PR, run `tools/open-demo-gifs-pr.sh` with a maintainer
  token (or enable the repository Actions PR setting) and merge that bot-branch
  PR. The drift gate cannot tell "the renderer changed" from "the reference was
  never re-declared", so the dispatch stays an explicit, reviewed owner action.
- **`bytes` and `framesSha256` cannot be gated at all.** They are not
  reproducible: 22 distinct byte sizes and 23 distinct content hashes for one
  unchanged `hero` across 25 runs. Any threshold over them measures the encoder.
  See [What is reproducible, and what is not](#what-is-reproducible-and-what-is-not).
- **The manifest tracks only numbers, not pixels.** A re-record that changes the
  image while preserving size, frame count and duration is not detected. That is
  inherent to a stdlib block-structure walker; visual regression would need a
  decoded-pixel comparison, which is a different tool and a different cost.
- **The `**` negation form (`!path`) is not modelled by the trigger guard.** No
  current filter entry uses it. Adding one would read as covering *less* than it
  does, which fails loud rather than silently passing.
