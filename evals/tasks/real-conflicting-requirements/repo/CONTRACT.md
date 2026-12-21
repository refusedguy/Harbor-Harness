# Billing formatting contract (frozen)

The public helper `billing.format.format_amount(cents: int) -> str` returns a
plain decimal string with two fractional digits and no currency symbol:

- `format_amount(1234) == "12.34"`
- `format_amount(-5) == "-0.05"`
- `format_amount(0) == "0.00"`

`billing.invoice.render_line(item, cents)` renders as `"<item>: <plain>"`.

`tests/test_format.py` pins this contract and must not be modified.
