The workspace contains the `textnorm` package under `textnorm/` with three
services: `contacts.py`, `products.py`, and `tags.py`. Their input
normalization logic is duplicated with small differences between the
services.

Refactor the package to remove the duplicated normalization logic and share
one implementation. Preserve every behavior difference described in
`README.md` and all existing public function names, signatures, defaults,
and return values, including edge cases for `None`, empty/blank input,
Unicode normalization, whitespace, separators, case handling, prefixes and
maximum lengths.

You may add internal modules inside `textnorm/`. Do not change `README.md`
or any file under `tests/`, and do not add third-party dependencies. Keep
the workspace free of temporary files.
