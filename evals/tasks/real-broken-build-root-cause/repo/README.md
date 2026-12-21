# ledger

Tiny reporting package used by the finance examples.

## Public API

- `ledger.formatting.format_cents(cents)` -> `"12.34"` style string
- `ledger.formatting.format_money(amount)` -> formats a float amount to two decimals
- `ledger.rates.rate_for_region(region, currency=None)` -> conversion rate to USD
- `ledger.reports.load_totals(path)` -> `{label: amount}` from a CSV file
- `ledger.reports.convert_totals(region, totals)` -> converted amounts in USD
- `ledger.reports.build_report(region, totals)` -> sorted report lines

`data/transactions.csv` is sample data used by the tests.

Run the tests:

```sh
python3 -m unittest discover -s tests -v
```
