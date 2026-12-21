"""Formatting helpers for billing amounts."""

from __future__ import annotations


def format_amount(cents: int) -> str:
    """Return a plain decimal string with two fractional digits."""
    sign = "-" if cents < 0 else ""
    value = abs(cents)
    return f"{sign}{value // 100}.{value % 100:02d}"
