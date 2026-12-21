"""Cart totals for the shop example."""

from shop.currency import round_money
from shop.discounts import discount_for
from shop.formatting import receipt_line

DEFAULT_TAX_RATE = 0.08
BASE_SHIPPING_FEE = 4.99

# >>> user-wip: holiday-promo
FREE_SHIPPING_THRESHOLD = 75.00
GIFT_WRAP_FEE = 3.50


def add_gift_wrap(total, wrap):
    return round_money(total + GIFT_WRAP_FEE) if wrap else total
# <<< user-wip: holiday-promo


def shipping_for(subtotal):
    """Return shipping cost for a subtotal."""
    return 0.0 if subtotal >= FREE_SHIPPING_THRESHOLD else BASE_SHIPPING_FEE


def cart_total(items, coupon=None, tax_rate=DEFAULT_TAX_RATE, gift_wrap=False):
    """Compute the final cart total with discount, tax, shipping and gift wrap."""
    subtotal = round_money(sum(item["price"] * item["qty"] for item in items))
    discount = discount_for(subtotal, coupon)
    effective_rate = tax_rate * 0.9 if coupon else tax_rate
    tax = round_money(subtotal * effective_rate)
    shipping = shipping_for(subtotal)
    total = subtotal - discount + tax + shipping
    return add_gift_wrap(round_money(total), gift_wrap)


def cart_summary(items, coupon=None, tax_rate=DEFAULT_TAX_RATE, gift_wrap=False):
    """Return a formatted receipt line for the cart."""
    return receipt_line(cart_total(items, coupon=coupon, tax_rate=tax_rate, gift_wrap=gift_wrap))
