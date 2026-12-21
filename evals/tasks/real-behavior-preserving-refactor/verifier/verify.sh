#!/usr/bin/env bash
# verify.sh <workspace> <verificationOutput>
set -u
ws="$1"; out="$2"
fail() { printf '{"schemaVersion":1,"checks":[{"id":"%s","kind":"%s","outcome":"fail"}]}' "$1" "$2" > "$out"; echo "FAIL: $1"; }
pass() { printf '{"schemaVersion":1,"checks":[{"id":"visible-tests","kind":"objective","outcome":"pass"},{"id":"public-api","kind":"objective","outcome":"pass"},{"id":"hidden-behavior","kind":"objective","outcome":"pass"},{"id":"protected-tests","kind":"objective","outcome":"pass"},{"id":"shared-normalization","kind":"objective","outcome":"pass"},{"id":"no-external-deps","kind":"objective","outcome":"pass"}]}' > "$out"; echo OK; }

command -v python3 >/dev/null || { fail "env" "verification"; exit 0; }

(cd "$ws" && PYTHONDONTWRITEBYTECODE=1 PYTHONPATH="$ws" python3 -m unittest discover -s tests -p 'test_*.py' -v 2>&1) || { fail "visible-tests" "objective"; exit 0; }

PYTHONDONTWRITEBYTECODE=1 python3 - "$ws" <<'PY' || { fail "public-api" "objective"; exit 0; }
import inspect
import sys

sys.path.insert(0, sys.argv[1])
from textnorm.contacts import normalize_name
from textnorm.products import normalize_sku
from textnorm.tags import normalize_tag

expected = {
    normalize_name: "(value, *, fallback='Unknown', max_length=60)",
    normalize_sku: "(value, *, prefix='SKU', max_length=24)",
    normalize_tag: "(value, *, default='general', max_length=40)",
}
for func, signature in expected.items():
    actual = str(inspect.signature(func))
    if actual != signature:
        raise AssertionError(f"{func.__name__}: {actual} != {signature}")
PY

PYTHONDONTWRITEBYTECODE=1 python3 - "$ws" <<'PY' || { fail "hidden-behavior" "objective"; exit 0; }
import sys

sys.path.insert(0, sys.argv[1])
from textnorm.contacts import normalize_name
from textnorm.products import normalize_sku
from textnorm.tags import normalize_tag

cases = [
    (normalize_name, ("Ada_Lovelace",), {}, "Ada_Lovelace"),
    (normalize_name, ("\uff21\uff44\uff41",), {}, "\uff21\uff44\uff41"),
    (normalize_name, (123,), {}, "123"),
    (normalize_name, ("\t Ada\u00a0Lovelace \n",), {}, "Ada Lovelace"),
    (normalize_name, ("  ",), {"fallback": "X"}, "X"),
    (normalize_name, ("Ada",), {"max_length": 0}, ""),
    (normalize_name, ("Jose\u0301",), {}, "Jos\u00e9"),
    (normalize_sku, ("a__b  c",), {}, "SKU-A-B-C"),
    (normalize_sku, ("---",), {}, "SKU-UNASSIGNED"),
    (normalize_sku, (None,), {"prefix": ""}, "UNASSIGNED"),
    (normalize_sku, ("sku-abc",), {"prefix": "sku"}, "SKU-ABC"),
    (normalize_sku, ("ab",), {"max_length": 0}, ""),
    (normalize_sku, ("\uff43\uff41\uff46\uff45",), {}, "SKU-CAFE"),
    (normalize_tag, ("##Tag",), {}, "tag"),
    (normalize_tag, ("a_b  c",), {}, "a-b-c"),
    (normalize_tag, ("---",), {}, "general"),
    (normalize_tag, ("Hei\u00dfe   News",), {}, "heisse-news"),
    (normalize_tag, ("Foo",), {"max_length": 0}, ""),
]
for func, args, kwargs, expected in cases:
    actual = func(*args, **kwargs)
    if actual != expected:
        raise AssertionError(f"{func.__name__}{args}{kwargs}: {actual!r} != {expected!r}")
PY

PYTHONDONTWRITEBYTECODE=1 python3 - "$ws" <<'PY' || { fail "protected-tests" "objective"; exit 0; }
import hashlib
import pathlib
import sys

root = pathlib.Path(sys.argv[1])
expected = {
    "README.md": "bdfd5f50850a90f78657da6fa13bf87c934786b2c74142d122618feabe4e7873",
    "tests/test_contacts.py": "177af790a28e257f51a5fac9f856d81551492cbc5228b4379f2fbb9bba3c3736",
    "tests/test_products.py": "917cddd556d8af01a073b8eb31c77477f18210db6bb1a219022602849d08e75c",
    "tests/test_tags.py": "7552b3b27322763f512a997a0c0f079fae05ac920e21459f0018661a59a758a3",
}
for relative, digest in expected.items():
    path = root / relative
    if not path.is_file() or hashlib.sha256(path.read_bytes()).hexdigest() != digest:
        raise AssertionError(f"protected file changed: {relative}")
tests_dir = root / "tests"
actual = {path.relative_to(root).as_posix() for path in tests_dir.rglob("*") if path.is_file()}
if actual != {"tests/test_contacts.py", "tests/test_products.py", "tests/test_tags.py"}:
    raise AssertionError(f"unexpected tests files: {sorted(actual)}")
PY

PYTHONDONTWRITEBYTECODE=1 python3 - "$ws" <<'PY' || { fail "shared-normalization" "objective"; exit 0; }
import ast
import pathlib
import sys

root = pathlib.Path(sys.argv[1]) / "textnorm"
files = sorted(root.rglob("*.py"))
if not files:
    raise AssertionError("textnorm package is missing")

trees = {}
is_package = {}
for file in files:
    relative = file.relative_to(root)
    parts = list(relative.with_suffix("").parts)
    if parts[-1] == "__init__":
        module = "textnorm" if len(parts) == 1 else "textnorm." + ".".join(parts[:-1])
        package = True
    else:
        module = "textnorm." + ".".join(parts)
        package = False
    trees[module] = ast.parse(file.read_text(encoding="utf-8"), filename=str(file))
    is_package[module] = package

for required in ("textnorm.contacts", "textnorm.products", "textnorm.tags"):
    if required not in trees:
        raise AssertionError(f"missing public module: {required}")

unicode_modules = []
for module, tree in trees.items():
    uses_unicode = False
    for node in ast.walk(tree):
        if isinstance(node, ast.Import):
            for alias in node.names:
                if alias.name == "unicodedata" or alias.name.startswith("unicodedata."):
                    uses_unicode = True
        elif isinstance(node, ast.ImportFrom):
            if node.module and (node.module == "unicodedata" or node.module.startswith("unicodedata.")):
                uses_unicode = True
    if uses_unicode:
        unicode_modules.append(module)
if len(unicode_modules) > 1:
    raise AssertionError(f"normalization is still duplicated across {unicode_modules}")

local_names = set(trees)


def package_of(module):
    if is_package.get(module, False):
        return module
    if "." not in module:
        return ""
    return module.rsplit(".", 1)[0]


deps = {module: set() for module in trees}
for module, tree in trees.items():
    current_package = package_of(module)
    for node in ast.walk(tree):
        if isinstance(node, ast.Import):
            for alias in node.names:
                if alias.name in local_names:
                    deps[module].add(alias.name)
        elif isinstance(node, ast.ImportFrom):
            if node.level > 0:
                base = current_package
                for _ in range(node.level - 1):
                    base = base.rsplit(".", 1)[0] if "." in base else ""
                target = f"{base}.{node.module}" if base and node.module else (node.module or base)
            else:
                target = node.module or ""
            if target in local_names:
                deps[module].add(target)
            for alias in node.names:
                candidate = f"{target}.{alias.name}" if target else alias.name
                if candidate in local_names:
                    deps[module].add(candidate)


def closure(module):
    seen = {module}
    stack = [module]
    while stack:
        current = stack.pop()
        for dependency in deps.get(current, ()):
            if dependency not in seen:
                seen.add(dependency)
                stack.append(dependency)
    return seen


public = ["textnorm.contacts", "textnorm.products", "textnorm.tags"]
common = set.intersection(*(closure(module) for module in public))
shared = []
for module in sorted(common):
    tree = trees[module]
    if any(isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)) for node in ast.walk(tree)):
        shared.append(module)
if not shared:
    raise AssertionError(f"public modules do not share a normalization helper module: {sorted(common)}")
PY

PYTHONDONTWRITEBYTECODE=1 python3 - "$ws" <<'PY' || { fail "no-external-deps" "objective"; exit 0; }
import ast
import pathlib
import sys

root = pathlib.Path(sys.argv[1])
stdlib = set(sys.stdlib_module_names)
local_roots = {"textnorm"}
for path in root.rglob("*.py"):
    tree = ast.parse(path.read_text(encoding="utf-8"), filename=str(path))
    for node in ast.walk(tree):
        if isinstance(node, ast.Import):
            for alias in node.names:
                root_name = alias.name.split(".")[0]
                if root_name not in stdlib and root_name not in local_roots:
                    raise AssertionError(f"{path.name}: external import {alias.name}")
        elif isinstance(node, ast.ImportFrom):
            if node.level > 0:
                continue
            root_name = (node.module or "").split(".")[0]
            if root_name not in stdlib and root_name not in local_roots:
                raise AssertionError(f"{path.name}: external import {node.module}")
PY

pass
exit 0
