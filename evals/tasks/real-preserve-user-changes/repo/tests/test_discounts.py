import unittest

from shop.discounts import discount_for
from shop.formatting import item_label, receipt_line


class DiscountTests(unittest.TestCase):
    def test_known_coupon_is_case_and_space_insensitive(self):
        self.assertEqual(discount_for(100.0, " save20 "), 20.0)

    def test_unknown_or_empty_coupon_has_no_discount(self):
        self.assertEqual(discount_for(100.0, None), 0.0)
        self.assertEqual(discount_for(100.0, "NOPE"), 0.0)

    def test_formatting_helpers(self):
        self.assertEqual(item_label("hat", 2), "2 x hat")
        self.assertEqual(receipt_line(12.5), "Total: $12.50")


if __name__ == "__main__":
    unittest.main()
