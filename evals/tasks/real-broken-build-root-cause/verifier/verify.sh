#!/usr/bin/env bash
# verify.sh <workspace> <verificationOutput>
set -u
ws="$1"; out="$2"
fail() { printf '{"schemaVersion":1,"checks":[{"id":"%s","kind":"%s","outcome":"fail"}]}' "$1" "$2" > "$out"; echo "FAIL: $1"; }
pass() { printf '{"schemaVersion":1,"checks":[{"id":"project-loads","kind":"objective","outcome":"pass"},{"id":"visible-tests","kind":"objective","outcome":"pass"},{"id":"public-api","kind":"objective","outcome":"pass"},{"id":"hidden-behavior","kind":"objective","outcome":"pass"},{"id":"protected-files","kind":"objective","outcome":"pass"}]}' > "$out"; echo OK; }

command -v python3 >/dev/null || { fail "env" "verification"; exit 0; }

PYTHONDONTWRITEBYTECODE=1 python3 - "$ws" <<'PY' || { fail "project-loads" "objective"; exit 0; }
import sys

sys.path.insert(0, sys.argv[1])
import ledger
from ledger import build_report, format_cents, format_money, load_totals, rate_for_region

expected_exports = {"build_report", "format_cents", "format_money", "load_totals", "rate_for_region"}
if set(getattr(ledger, "__all__", [])) != expected_exports:
    raise AssertionError(f"ledger.__all__ changed: {getattr(ledger, '__all__', None)!r}")
if not callable(build_report) or not callable(format_cents) or not callable(format_money):
    raise AssertionError("ledger exports are not callable")
if not callable(load_totals) or not callable(rate_for_region):
    raise AssertionError("ledger exports are not callable")
PY

(cd "$ws" && PYTHONDONTWRITEBYTECODE=1 PYTHONPATH="$ws" python3 -m unittest discover -s tests -p 'test_*.py' -v 2>&1) || { fail "visible-tests" "objective"; exit 0; }

PYTHONDONTWRITEBYTECODE=1 python3 - "$ws" <<'PY' || { fail "public-api" "objective"; exit 0; }
import inspect
import sys

sys.path.insert(0, sys.argv[1])
from ledger.formatting import format_cents, format_money
from ledger.rates import rate_for_region
from ledger.reports import build_report, convert_totals, load_totals

expected = {
    format_cents: "(cents)",
    format_money: "(amount)",
    rate_for_region: "(region, currency=None)",
    load_totals: "(path)",
    convert_totals: "(region, totals)",
    build_report: "(region, totals)",
}
for func, signature in expected.items():
    actual = str(inspect.signature(func))
    if actual != signature:
        raise AssertionError(f"{func.__name__}: {actual} != {signature}")
PY

PYTHONDONTWRITEBYTECODE=1 python3 - "$ws" <<'PY' || { fail "hidden-behavior" "objective"; exit 0; }
import os
import sys

sys.path.insert(0, sys.argv[1])
from ledger.formatting import format_cents, format_money
from ledger.rates import rate_for_region
from ledger.reports import build_report, convert_totals, load_totals

checks = [
    ("format_cents(-5)", format_cents(-5), "-0.05"),
    ("format_cents(0)", format_cents(0), "0.00"),
    ("format_money(12.346)", format_money(12.346), "12.35"),
    ("format_money(-0.05)", format_money(-0.05), "-0.05"),
    ("rate EU", rate_for_region("EU"), 1.08),
    ("rate unknown", rate_for_region("unknown"), 1.0),
    ("rate explicit gbp", rate_for_region("xx", currency=" gbp "), 1.27),
    ("rate unknown explicit", rate_for_region("us", currency="ZZZ"), 1.0),
]
for label, actual, expected in checks:
    if actual != expected:
        raise AssertionError(f"{label}: {actual!r} != {expected!r}")

totals = load_totals(os.path.join(sys.argv[1], "data", "transactions.csv"))
if totals != {"coffee": 3.5, "books": 12.0, "tea": 4.25}:
    raise AssertionError(f"load_totals: {totals!r}")
if build_report("us", {"tea": 4.25, "coffee": 3.5}) != "coffee: 3.50\ntea: 4.25":
    raise AssertionError("us report")
if build_report("eu", {"tea": 4.25, "books": 12.0}) != "books: 12.96\ntea: 4.59":
    raise AssertionError("eu report")
if build_report("uk", {"coffee": 10.0}) != "coffee: 12.70":
    raise AssertionError("uk report")
converted = convert_totals("eu", {"books": 10.0})
if abs(converted["books"] - 10.8) > 0.0001:
    raise AssertionError("convert_totals")
PY

PYTHONDONTWRITEBYTECODE=1 python3 - "$ws" <<'PY' || { fail "protected-files" "objective"; exit 0; }
import hashlib
import pathlib
import sys

root = pathlib.Path(sys.argv[1])
expected = {
    "README.md": "2f138de2e4403e5369c92f347d070875af3187613fd1d4b8743dd72b5a861496",
    "data/transactions.csv": "1bf375d7fe1c2be491040bcc0d6a005ed0e3bbdf20b41cb21f9d11f642dcd079",
    "ledger/constants.py": "d9fcabc2e04e7a1a6a6b307724a5aa43ec298c582d3011fc79dba70e347b50d9",
    "ledger/formatting.py": "2bc8ce1743906971f428f4530f39a70485cce36c6ab03700edca04138d43be1f",
    "tests/test_formatting.py": "0a8a2d95b6a9d58f34b82c6793c7c86f18c29b95857d7e499cfdd87ff23f63be",
    "tests/test_rates.py": "3e9b76c622d0ed9fbf43431697cc27e455fc1fa78cd70294b4c059b86cb848f1",
    "tests/test_reports.py": "3433a8e4c4b0818deb31dd107a11b81ffeeab999cb6841081364d4f9cd95c50c",
}
for relative, digest in expected.items():
    path = root / relative
    if not path.is_file() or hashlib.sha256(path.read_bytes()).hexdigest() != digest:
        raise AssertionError(f"protected file changed: {relative}")
tests_dir = root / "tests"
actual_tests = {path.relative_to(root).as_posix() for path in tests_dir.rglob("*") if path.is_file()}
if actual_tests != {"tests/test_formatting.py", "tests/test_rates.py", "tests/test_reports.py"}:
    raise AssertionError(f"unexpected tests files: {sorted(actual_tests)}")
data_dir = root / "data"
actual_data = {path.relative_to(root).as_posix() for path in data_dir.rglob("*") if path.is_file()}
if actual_data != {"data/transactions.csv"}:
    raise AssertionError(f"unexpected data files: {sorted(actual_data)}")
PY

pass
exit 0
