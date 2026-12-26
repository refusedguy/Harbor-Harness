# tools/ui-artifacts

Real-terminal UI artifact capture for Harbor pull requests.

- `capture.sh`: entry point. Starts Xvfb when needed and runs `ui_artifacts.py`.
- `ui_artifacts.py`: scenario runner, tmux/xdotool/ImageMagick capture,
  assertions, gallery, sticky-comment and job-summary writer.
- `ui-gallery.sh`: one-command wrapper for the headless
  `harbor ui-debug --all --out <dir>` gallery (deterministic PNG screenshots,
  contact sheets, `index.html`, `manifest.json`; no display or LLM needed).
- `mock_provider.py`: loopback-only OpenAI-compatible mock used during capture.
- `install-ci-deps.sh`: CI-only Ubuntu installer for Xvfb, tmux, xdotool,
  ImageMagick, fonts, and the pinned Ghostty package.

Usage:

```bash
tools/ui-artifacts/capture.sh --cli <Harbor.App.Cli or .dll> --out <dir>
tools/ui-artifacts/ui-gallery.sh --cli <Harbor.App.Cli> --out <dir>
python3 tools/ui-artifacts/ui_artifacts.py --self-test
```

See [docs/UI_ARTIFACTS.md](../../docs/UI_ARTIFACTS.md) for triggers, scenario
coverage, artifacts, the notification contract, and limitations, and
[docs/UI_DEBUG.md](../../docs/UI_DEBUG.md) for the headless scenario matrix,
CLI examples and adding scenarios.
