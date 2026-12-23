#!/bin/sh
# Deterministic checks for the brand SVGs in this directory.
# Requires xmllint for XML well-formedness. Run from anywhere:
#   sh assets/brand/check-svg.sh
set -u

dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)

if ! command -v xmllint >/dev/null 2>&1; then
  echo "check-svg: xmllint is required but not on PATH" >&2
  exit 2
fi

expected="harbor-seal-icon.svg harbor-seal-hero-dark.svg harbor-seal-hero-light.svg portopus-icon.svg portopus-hero-dark.svg portopus-hero-light.svg harbor-shackle-h-icon.svg harbor-shackle-h-hero-dark.svg harbor-shackle-h-hero-light.svg harbor-beacon-pulse-icon.svg harbor-beacon-pulse-hero-dark.svg harbor-beacon-pulse-hero-light.svg harbor-anchor-shackle-icon.svg harbor-anchor-shackle-hero-dark.svg harbor-anchor-shackle-hero-light.svg"

fail=0
total=0
for file in "$dir"/*.svg; do
  total=$((total + 1))
done

for name in $expected; do
  file="$dir/$name"
  if [ ! -f "$file" ]; then
    echo "check-svg: missing $name" >&2
    fail=1
    continue
  fi

  if ! xmllint --noout "$file" 2>/dev/null; then
    echo "check-svg: $name is not well-formed XML" >&2
    fail=1
  fi

  case "$name" in
    *-icon.svg) want='width="256" height="256" viewBox="0 0 256 256"' ;;
    *) want='width="1200" height="360" viewBox="0 0 1200 360"' ;;
  esac
  if ! awk -v want="$want" 'index($0, want) { ok = 1 } END { exit !ok }' "$file"; then
    echo "check-svg: $name does not carry $want" >&2
    fail=1
  fi

  if ! awk '/<title/{ ok = 1 } END { exit !ok }' "$file"; then
    echo "check-svg: $name has no title element" >&2
    fail=1
  fi

  if ! awk '/<desc/{ ok = 1 } END { exit !ok }' "$file"; then
    echo "check-svg: $name has no desc element" >&2
    fail=1
  fi

  for pat in '<script' '<image' '<text' '<foreignObject' '<link' 'font-family' '@font-face' 'href="http' "href='http" 'url(http' 'href="/'; do
    if awk -v pat="$pat" 'index($0, pat) { found = 1 } END { exit !found }' "$file"; then
      echo "check-svg: $name contains forbidden markup: $pat" >&2
      fail=1
    fi
  done

  if ! awk '
    BEGIN { sq = sprintf("%c", 39); pat = "href=\"[^\"]*\"|href=" sq "[^" sq "]*" sq }
    {
      rest = $0
      while (match(rest, pat)) {
        token = substr(rest, RSTART, RLENGTH)
        value = substr(token, 7, length(token) - 7)
        if (substr(value, 1, 1) != "#") { bad = 1 }
        rest = substr(rest, RSTART + RLENGTH)
      }
    }
    END { exit bad }
  ' "$file"; then
    echo "check-svg: $name has an href that is not an internal reference" >&2
    fail=1
  fi

  if ! awk '
    {
      line = $0
      n = length(line)
      for (i = 1; i + 6 <= n; i++) {
        if (substr(line, i, 1) == "#") {
          token = substr(line, i, 7)
          if (token ~ /^#[0-9A-Fa-f][0-9A-Fa-f][0-9A-Fa-f][0-9A-Fa-f][0-9A-Fa-f][0-9A-Fa-f]$/) {
            upper = toupper(token)
            if (!(upper == "#070B12" || upper == "#38BDF8" || upper == "#F59E0B" || upper == "#E2E8F0")) {
              print token > "/dev/stderr"
              bad = 1
            }
          }
        }
      }
    }
    END { exit bad }
  ' "$file"; then
    echo "check-svg: $name uses a colour outside the brand palette" >&2
    fail=1
  fi
done

if [ "$total" -ne 15 ]; then
  echo "check-svg: expected 15 svg files in $dir, found $total" >&2
  fail=1
fi

if [ "$fail" -ne 0 ]; then
  echo "check-svg: FAILED" >&2
  exit 1
fi

echo "check-svg: OK, 15 svg files passed."
