# textnorm

Small text normalization helpers used by three services:

- `textnorm.contacts.normalize_name(value, *, fallback="Unknown", max_length=60)`
- `textnorm.products.normalize_sku(value, *, prefix="SKU", max_length=24)`
- `textnorm.tags.normalize_tag(value, *, default="general", max_length=40)`

## Behavior

- `contacts`: `None` or blank input becomes `fallback`; Unicode NFC normalization;
  leading/trailing whitespace trimmed; internal whitespace runs collapsed to one
  space; case preserved; underscores preserved; result truncated to `max_length`
  characters without a trailing space.
- `products`: `None` or input that normalizes to nothing becomes `"UNASSIGNED"`;
  Unicode NFKC normalization; whitespace and underscores become `-`, repeated `-`
  collapse, leading/trailing `-` stripped, uppercase; `prefix` (trimmed and
  uppercased) prepended with `-` unless the value already starts with it; result
  truncated to `max_length` characters without a trailing `-`.
- `tags`: `None` or blank input becomes `default`; leading `#` removed; Unicode
  NFKC normalization; whitespace and underscores become `-`, repeated `-`
  collapse, casefolded; result truncated to `max_length` characters without a
  trailing `-`.

## Examples

```text
normalize_name("  Ada   Lovelace ")          -> "Ada Lovelace"
normalize_sku("  blue_hat   large ")        -> "SKU-BLUE-HAT-LARGE"
normalize_tag("  #Python   News ")          -> "python-news"
```

No third-party dependencies. Run tests:

```sh
python3 -m unittest discover -s tests -v
```
