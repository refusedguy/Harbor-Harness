import unittest

from shop.cart import cart_summary, cart_total, shipping_for


class CartTotalTests(unittest.TestCase):
    def test_no_discount_or_wrap(self):
        items = [{"price": 20.0, "qty": 1}]
        self.assertEqual(cart_total(items), 26.59)

    def test_discount_tax_and_free_shipping(self):
        items = [{"price": 100.0, "qty": 1}]
        self.assertEqual(cart_total(items, coupon="SAVE10"), 97.2)

    def test_gift_wrap_uses_user_helper(self):
        items = [{"price": 80.0, "qty": 1}]
        self.assertEqual(cart_total(items, coupon="SAVE10", gift_wrap=True), 81.26)

    def test_shipping_threshold_uses_user_promo_value(self):
        self.assertEqual(shipping_for(74.99), 4.99)
        self.assertEqual(shipping_for(75.0), 0.0)

    def test_receipt_summary(self):
        items = [{"price": 10.0, "qty": 2}]
        self.assertEqual(cart_summary(items), "Total: $26.59")


if __name__ == "__main__":
    unittest.main()
