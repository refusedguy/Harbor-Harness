"""Display-name normalization for the contacts service."""

from textnorm.normalize import normalize_core, truncate

DEFAULT_FALLBACK = "Unknown"
DEFAULT_MAX_LENGTH = 60


def normalize_name(value, *, fallback=DEFAULT_FALLBACK, max_length=DEFAULT_MAX_LENGTH):
    """Normalize a display name without changing letter case."""
    text = normalize_core(value, unicode_form="NFKC", separator=" ")
    if not text:
        return fallback
    return truncate(text, max_length, " ")
