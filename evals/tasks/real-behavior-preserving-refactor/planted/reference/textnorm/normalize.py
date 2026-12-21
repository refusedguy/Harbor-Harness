"""Shared normalization primitives for the textnorm package."""

import re
import unicodedata


def coerce_text(value):
    if value is None:
        return ""
    return str(value)


def normalize_unicode(text, form):
    return unicodedata.normalize(form, text)


def collapse_tokens(text, separator):
    tokens = text.strip().split()
    return separator.join(tokens)


def collapse_separator_tokens(text, separator):
    return re.sub(re.escape(separator) + r"{2,}", separator, text).strip(separator)


def truncate(text, max_length, trim_chars):
    if max_length <= 0:
        return ""
    return text[:max_length].rstrip(trim_chars)


def normalize_core(
    value,
    *,
    unicode_form,
    separator,
    case=None,
    strip_hash=False,
    underscore_to_space=False,
    collapse_separator=False,
):
    text = coerce_text(value)
    text = normalize_unicode(text, unicode_form)
    text = text.strip()
    if strip_hash and text.startswith("#"):
        text = text.lstrip("#").strip()
    if underscore_to_space:
        text = text.replace("_", " ")
    text = collapse_tokens(text, separator)
    if collapse_separator:
        text = collapse_separator_tokens(text, separator)
    if case == "upper":
        text = text.upper()
    elif case == "casefold":
        text = text.casefold()
    return text
