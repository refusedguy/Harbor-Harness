"""Display-name normalization for the contacts service."""

import unicodedata

DEFAULT_FALLBACK = "Unknown"
DEFAULT_MAX_LENGTH = 60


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


def normalize_name(value, *, fallback=DEFAULT_FALLBACK, max_length=DEFAULT_MAX_LENGTH):
    """Normalize a display name without changing letter case."""
    text = _coerce_text(value)
    text = _normalize_unicode(text, "NFC")
    text = _collapse_tokens(text, " ")
    if not text:
        return fallback
    return _truncate(text, max_length, " ")
