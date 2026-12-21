"""Money rounding and formatting helpers."""


def round_money(amount):
    """Round a float amount to cents and discard tiny float noise."""
    return round(amount + 1e-9, 2)


def format_money(amount):
    """Format an amount as a US dollar string."""
    return f"${amount:.2f}"
