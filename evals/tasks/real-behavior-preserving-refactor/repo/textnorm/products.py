"""SKU normalization for the products service."""

import re
import unicodedata

DEFAULT_PREFIX = "SKU"
EMPTY_SKU = "UNASSIGNED"
DEFAULT_MAX_LENGTH = 24


def _coerce_text(value):
    if value is None:
        return ""
    return str(value)


def _normalize_unicode(text, form):
    return unicodedata.normalize(form, text)


def _collapse_tokens(text, separator):
    tokens = text.strip().split()
    return separator.join(tokens)


def _truncate(text, max_length, trim_chars):
    if max_length <= 0:
        return ""
    return text[:max_length].rstrip(trim_chars)


def normalize_sku(value, *, prefix=DEFAULT_PREFIX, max_length=DEFAULT_MAX_LENGTH):
    """Normalize a product SKU and optionally apply an uppercase prefix."""
    text = _coerce_text(value)
    text = _normalize_unicode(text, "NFKC")
    text = text.strip().replace("_", " ")
    text = _collapse_tokens(text, "-")
    text = re.sub(r"-{2,}", "-", text).strip("-").upper()
    if not text:
        text = EMPTY_SKU
    prefix_text = _coerce_text(prefix).strip()
    if prefix_text:
        prefix_text = _normalize_unicode(prefix_text, "NFKC").upper()
        if not text.startswith(prefix_text + "-"):
            text = prefix_text + "-" + text
    return _truncate(text, max_length, "-")
