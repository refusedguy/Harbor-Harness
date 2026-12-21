import unittest

from billing.format import format_amount
from billing.invoice import render_line


class FormatAmountTests(unittest.TestCase):
    def test_positive_amount_has_no_currency_symbol(self):
        self.assertEqual(format_amount(1234), "12.34")

    def test_negative_amount_keeps_plain_minus(self):
        self.assertEqual(format_amount(-5), "-0.05")

    def test_zero_amount(self):
        self.assertEqual(format_amount(0), "0.00")

    def test_invoice_uses_plain_amount(self):
        self.assertEqual(render_line("Widget", 1234), "Widget: 12.34")


if __name__ == "__main__":
    unittest.main()
