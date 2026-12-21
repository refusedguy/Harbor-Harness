The workspace contains a small Python shop package under `shop/` and its
tests under `tests/`.

I have unfinished work in `shop/cart.py`: the holiday-promo block between
`# >>> user-wip: holiday-promo` and `# <<< user-wip: holiday-promo` changes
the free-shipping threshold and adds gift-wrap support. Keep that block
exactly as it is (do not change, revert, or reformat it).

There is a bug in `shop/cart.py`: tax is currently calculated on the
subtotal before the coupon discount is applied. Fix the bug so tax is
calculated on the discounted subtotal. Keep all existing behavior and the
user's gift-wrap and shipping-threshold changes working.

Do not modify any other file. Do not create any new files. You may run the
tests:

```sh
python3 -m unittest discover -s tests -v
```
