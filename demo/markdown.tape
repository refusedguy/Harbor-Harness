# Streaming markdown demo — the real W16 workspace shell streaming a rich
# markdown answer (heading, ordered list, fenced code, table) through the
# production timeline, then docking the Diff Preview panel and resizing it
# live. Deterministic storyboard (demo/storyboards.py); no LLM or API keys.
#
# Prepare:   demo/prepare-storyboards.sh markdown
# Local:     vhs demo/markdown.tape
# CI:        .github/workflows/demo.yml (pinned toolchain in demo/toolchain.lock)
Output "assets/demo/markdown-raw.gif"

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
Type "demo/run-scene.sh markdown cellforge"
Enter
Sleep 2s
Show
Sleep 44s
