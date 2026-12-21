"""Currency conversion rates."""

from ledger.constants import DEFAULT_CURRENCY

RATES = {
    "USD": 1.0,
    "EUR": 1.08,
    "GBP": 1.27,
}

REGION_CURRENCY = {
    "us": "USD",
    "eu": "EUR",
    "uk": "GBP",
}


def rate_for_region(region, currency=None):
    """Return the USD conversion rate for a region or explicit currency."""
    if currency is None:
        code = REGION_CURRENCY.get((region or "").strip().lower(), DEFAULT_CURRENCY)
    else:
        code = currency.strip().upper()
    return RATES.get(code, RATES[DEFAULT_CURRENCY])
