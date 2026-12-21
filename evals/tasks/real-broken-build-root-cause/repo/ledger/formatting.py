"""Formatting helpers for ledger amounts."""

from ledger.constants import CENTS_PER_UNIT


def format_cents(cents):
    """Format an integer number of cents as a two-decimal string."""
    sign = "-" if cents < 0 else ""
    value = abs(int(cents))
    units, remainder = divmod(value, CENTS_PER_UNIT)
    return f"{sign}{units}.{remainder:02d}"


def format_money(amount):
    """Format a float amount as a two-decimal string."""
    cents = int(round(amount * CENTS_PER_UNIT))
    return format_cents(cents)
