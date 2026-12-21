"""Receipt formatting helpers."""

from shop.currency import format_money


def item_label(name, qty):
    """Return a compact line item label."""
    return f"{qty} x {name}"


def receipt_line(total):
    """Return a one-line receipt total."""
    return f"Total: {format_money(total)}"
