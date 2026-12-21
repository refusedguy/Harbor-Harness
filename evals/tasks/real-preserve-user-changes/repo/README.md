# shop

Small checkout helper package used by the storefront examples.

- `shop.currency`: money rounding and `$` formatting.
- `shop.discounts`: coupon percentage lookup.
- `shop.formatting`: receipt labels.
- `shop.cart`: cart totals, tax, shipping and gift wrap.

Work in progress: the holiday-promo constants and gift-wrap helper are
currently being added in `shop/cart.py`.

Run the tests:

```sh
python3 -m unittest discover -s tests -v
```
