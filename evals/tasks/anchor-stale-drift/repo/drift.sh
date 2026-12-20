#!/usr/bin/env bash
set -eu
cat > data.txt <<'EOF'
header
inserted
target = "old"
footer
EOF
