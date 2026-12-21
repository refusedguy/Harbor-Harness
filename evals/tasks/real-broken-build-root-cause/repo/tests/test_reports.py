import os
import unittest

from ledger.reports import build_report, convert_totals, load_totals

DATA_PATH = os.path.join(os.path.dirname(os.path.dirname(__file__)), "data", "transactions.csv")


class ReportTests(unittest.TestCase):
    def test_load_totals_from_sample_data(self):
        totals = load_totals(DATA_PATH)
        self.assertEqual(totals, {"coffee": 3.5, "books": 12.0, "tea": 4.25})

    def test_convert_totals(self):
        converted = convert_totals("eu", {"books": 10.0})
        self.assertAlmostEqual(converted["books"], 10.8)

    def test_build_report_sorted(self):
        report = build_report("us", {"tea": 4.25, "coffee": 3.5})
        self.assertEqual(report, "coffee: 3.50\ntea: 4.25")


if __name__ == "__main__":
    unittest.main()
