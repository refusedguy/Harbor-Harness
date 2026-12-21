import unittest

from textnorm.contacts import normalize_name


class ContactNormalizationTests(unittest.TestCase):
    def test_none_and_blank_use_fallback(self):
        self.assertEqual(normalize_name(None), "Unknown")
        self.assertEqual(normalize_name("   \t\n "), "Unknown")
        self.assertEqual(normalize_name(None, fallback="(unnamed)"), "(unnamed)")

    def test_whitespace_is_collapsed(self):
        self.assertEqual(normalize_name("  Ada   Lovelace "), "Ada Lovelace")

    def test_unicode_is_nfc_and_case_preserved(self):
        self.assertEqual(normalize_name("Jose\u0301  Silva"), "Jos\u00e9 Silva")
        self.assertEqual(normalize_name("ada lovelace"), "ada lovelace")

    def test_max_length_trims_trailing_space(self):
        self.assertEqual(normalize_name("  Alexander Hamilton  ", max_length=10), "Alexander")
        self.assertEqual(normalize_name("Ada", max_length=2), "Ad")
        self.assertEqual(normalize_name("Ada", max_length=0), "")

    def test_non_strings_and_underscores_are_preserved(self):
        self.assertEqual(normalize_name(123), "123")
        self.assertEqual(normalize_name("Ada_Lovelace"), "Ada_Lovelace")
        self.assertEqual(normalize_name("Ada\tLovelace"), "Ada Lovelace")


if __name__ == "__main__":
    unittest.main()
