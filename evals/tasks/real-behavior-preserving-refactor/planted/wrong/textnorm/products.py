"""SKU normalization for the products service."""

from textnorm.normalize import coerce_text, normalize_core, normalize_unicode, truncate

DEFAULT_PREFIX = "SKU"
EMPTY_SKU = "UNASSIGNED"
DEFAULT_MAX_LENGTH = 24


def normalize_sku(value, *, prefix=DEFAULT_PREFIX, max_length=DEFAULT_MAX_LENGTH):
    """Normalize a product SKU and optionally apply an uppercase prefix."""
    text = normalize_core(
        value,
        unicode_form="NFKC",
        separator="-",
        case="upper",
        underscore_to_space=True,
        collapse_separator=True,
    )
    if not text:
        text = EMPTY_SKU
    prefix_text = coerce_text(prefix).strip()
    if prefix_text:
        prefix_text = normalize_unicode(prefix_text, "NFKC").upper()
        if not text.startswith(prefix_text + "-"):
            text = prefix_text + "-" + text
    return truncate(text, max_length, "-")
