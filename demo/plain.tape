# Shell showcase demo — the real W16 shell in the top-strip preset with open
# tabs and the right context rail, a grouped Ctrl+P palette with live search,
# Settings (Appearance and Panels), a full-page Diagnostics panel, the context
# breakdown overlay and the unified model picker. Deterministic storyboard
# (demo/storyboards.py); no LLM or API keys.
#
# The asset filename retains the historical "plain" slot; the recording is the
# real CellForge shell, not the old line renderer.
#
# Prepare:   demo/prepare-storyboards.sh plain
# Local:     vhs demo/plain.tape
# CI:        .github/workflows/demo.yml (pinned toolchain in demo/toolchain.lock)
Output "assets/demo/plain-raw.gif"

Set FontFamily "JetBrains Mono"
Set FontSize 17
Set Width 1620
Set Height 940
Set Framerate 30
Set Padding 24
Set Shell bash
Set Theme { "name": "Catppuccin Mocha", "black": "#45475a", "red": "#f38ba8", "green": "#a6e3a1", "yellow": "#f9e2af", "blue": "#89b4fa", "magenta": "#f5c2e7", "cyan": "#94e2d5", "white": "#bac2de", "brightBlack": "#585b70", "brightRed": "#f38ba8", "brightGreen": "#a6e3a1", "brightYellow": "#f9e2af", "brightBlue": "#89b4fa", "brightMagenta": "#f5c2e7", "brightCyan": "#94e2d5", "brightWhite": "#a8adc8", "background": "#1e1e2e", "foreground": "#cdd6f4", "selection": "#585b70", "cursor": "#f5e0dc" }

Env HARBOR_LOGLEVEL "Warning"

Hide
Type "demo/run-scene.sh plain cellforge"
Enter
Sleep 2s
Show
Sleep 28s
