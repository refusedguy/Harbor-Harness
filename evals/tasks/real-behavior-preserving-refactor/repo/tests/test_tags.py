import unittest

from textnorm.tags import normalize_tag


class TagNormalizationTests(unittest.TestCase):
    def test_empty_values_use_default(self):
        self.assertEqual(normalize_tag(None), "general")
        self.assertEqual(normalize_tag("   "), "general")
        self.assertEqual(normalize_tag(None, default="misc"), "misc")

    def test_hash_and_whitespace_are_normalized(self):
        self.assertEqual(normalize_tag("  #Python   News "), "python-news")
        self.assertEqual(normalize_tag("python_news"), "python-news")

    def test_casefold_and_unicode(self):
        self.assertEqual(normalize_tag("Stra\u00dfe"), "strasse")
        self.assertEqual(normalize_tag("\uff26\uff4f\uff4f"), "foo")

    def test_max_length_trims_trailing_hyphen(self):
        self.assertEqual(normalize_tag("python-news", max_length=6), "python")
        self.assertEqual(normalize_tag("Foo", max_length=0), "")

    def test_extra_hashes_and_separators(self):
        self.assertEqual(normalize_tag("##Tag"), "tag")
        self.assertEqual(normalize_tag("a_b  c"), "a-b-c")
        self.assertEqual(normalize_tag("---"), "general")


if __name__ == "__main__":
    unittest.main()
