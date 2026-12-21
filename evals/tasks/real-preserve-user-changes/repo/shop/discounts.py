"""Coupon discount lookup."""

COUPONS = {
    "SAVE10": 0.10,
    "SAVE20": 0.20,
}


def discount_for(subtotal, coupon=None):
    """Return the discount amount for a server-side coupon code."""
    if not coupon:
        return 0.0
    key = coupon.strip().upper()
    rate = COUPONS.get(key, 0.0)
    return round(subtotal * rate, 2)
