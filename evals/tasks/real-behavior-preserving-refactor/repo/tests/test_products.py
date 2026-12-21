import unittest

from textnorm.products import normalize_sku


class ProductNormalizationTests(unittest.TestCase):
    def test_empty_values_become_unassigned(self):
        self.assertEqual(normalize_sku(None), "SKU-UNASSIGNED")
        self.assertEqual(normalize_sku("   "), "SKU-UNASSIGNED")

    def test_whitespace_and_underscores_become_hyphens(self):
        self.assertEqual(normalize_sku("  blue_hat   large "), "SKU-BLUE-HAT-LARGE")

    def test_fullwidth_unicode_and_prefix(self):
        self.assertEqual(normalize_sku("  \uff23\uff41\uff46\uff45_\uff21  "), "SKU-CAFE-A")
        self.assertEqual(normalize_sku("abc", prefix="  item  "), "ITEM-ABC")
        self.assertEqual(normalize_sku("sku-abc", prefix="sku"), "SKU-ABC")
        self.assertEqual(normalize_sku("abc", prefix=""), "ABC")

    def test_max_length_trims_trailing_hyphen(self):
        self.assertEqual(normalize_sku("very-long-product-code", max_length=14), "SKU-VERY-LONG")
        self.assertEqual(normalize_sku("ab", max_length=0), "")

    def test_repeated_separators_and_prefixless_empty(self):
        self.assertEqual(normalize_sku("a__b  c"), "SKU-A-B-C")
        self.assertEqual(normalize_sku("---"), "SKU-UNASSIGNED")
        self.assertEqual(normalize_sku(None, prefix=""), "UNASSIGNED")


if __name__ == "__main__":
    unittest.main()
