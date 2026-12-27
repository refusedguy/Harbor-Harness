# Harbor hero demo — the real W16 shell: animated welcome stage (scene, water,
# particles, docked mascot) transitions into the workspace shell with the
# sessions sidebar, right context sidebar, tabs, composer, streamed markdown,
# tool card, approval gate and settled result. Real production CellForge
# widgets driven by a deterministic storyboard (demo/storyboards.py); no LLM,
# no network, no API keys.
#
# Prepare:   demo/prepare-storyboards.sh hero
# Local:     vhs demo/hero.tape
# CLI:       ./apps/Harbor.App.Cli/bin/Release/net11.0/Harbor.App.Cli ui-debug \
#                assets/demo/storyboard/hero.json --present --hold 150 --linger 30000
# CI:        .github/workflows/demo.yml (pinned toolchain in demo/toolchain.lock;
#            every GIF is frame-normalised by harbor-gates demo-repro with the
#            scene schedule).
Output "assets/demo/hero-raw.gif"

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
Type "demo/run-scene.sh hero cellforge"
Enter
# Let the prepared storyboard paint and hold its first real-shell frame before
# the terminal is revealed. START_HOLD in the scenario keeps that first frame
# on screen past this pause; the trailing Sleep covers the whole storyboard and
# ends while the final frame is still held in the alternate screen.
Sleep 2s
Show
Sleep 42s
