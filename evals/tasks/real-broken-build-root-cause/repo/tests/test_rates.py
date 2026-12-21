import unittest

from ledger.rates import rate_for_region


class RateTests(unittest.TestCase):
    def test_region_rates(self):
        self.assertEqual(rate_for_region("us"), 1.0)
        self.assertEqual(rate_for_region(" EU "), 1.08)
        self.assertEqual(rate_for_region("uk"), 1.27)

    def test_unknown_region_uses_base_currency(self):
        self.assertEqual(rate_for_region("mars"), 1.0)
        self.assertEqual(rate_for_region(None), 1.0)

    def test_explicit_currency(self):
        self.assertEqual(rate_for_region("us", currency=" eur "), 1.08)
        self.assertEqual(rate_for_region("eu", currency="ZZZ"), 1.0)


if __name__ == "__main__":
    unittest.main()
