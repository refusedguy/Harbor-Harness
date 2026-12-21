"""Tag normalization for the tags service."""

import re
import unicodedata

DEFAULT_TAG = "general"
DEFAULT_MAX_LENGTH = 40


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


def normalize_tag(value, *, default=DEFAULT_TAG, max_length=DEFAULT_MAX_LENGTH):
    """Normalize a tag to lowercase words joined by hyphens."""
    text = _coerce_text(value)
    text = _normalize_unicode(text, "NFKC")
    text = text.strip()
    if text.startswith("#"):
        text = text.lstrip("#").strip()
    text = text.replace("_", " ")
    text = _collapse_tokens(text, "-")
    text = re.sub(r"-{2,}", "-", text).strip("-")
    text = text.casefold()
    if not text:
        return default
    return _truncate(text, max_length, "-")
