import unittest

from ledger.formatting import format_cents, format_money


class FormattingTests(unittest.TestCase):
    def test_format_cents(self):
        self.assertEqual(format_cents(0), "0.00")
        self.assertEqual(format_cents(5), "0.05")
        self.assertEqual(format_cents(1234), "12.34")
        self.assertEqual(format_cents(-250), "-2.50")

    def test_format_money(self):
        self.assertEqual(format_money(0), "0.00")
        self.assertEqual(format_money(12.346), "12.35")
        self.assertEqual(format_money(-0.05), "-0.05")


if __name__ == "__main__":
    unittest.main()
