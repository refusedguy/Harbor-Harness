"""Tag normalization for the tags service."""

from textnorm.normalize import normalize_core, truncate

DEFAULT_TAG = "general"
DEFAULT_MAX_LENGTH = 40


def normalize_tag(value, *, default=DEFAULT_TAG, max_length=DEFAULT_MAX_LENGTH):
    """Normalize a tag to lowercase words joined by hyphens."""
    text = normalize_core(
        value,
        unicode_form="NFKC",
        separator="-",
        case="casefold",
        strip_hash=True,
        underscore_to_space=True,
        collapse_separator=True,
    )
    if not text:
        return default
    return truncate(text, max_length, "-")
