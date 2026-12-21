"""Report helpers built on rates and formatting."""

import csv

from ledger.formatting import format_dollars, format_cents
from ledger.rates import rate_for_region


def load_totals(path):
    """Load label -> amount totals from a two-column CSV file."""
    totals = {}
    with open(path, newline="", encoding="utf-8") as handle:
        for row in csv.DictReader(handle):
            label = row["label"].strip()
            totals[label] = totals.get(label, 0.0) + float(row["amount"])
    return totals


def convert_totals(region, totals):
    """Convert a mapping of label -> amount to USD using the region rate."""
    rate = rate_for_region(region)
    return {label: amount * rate for label, amount in totals.items()}


def build_report(region, totals):
    """Build sorted report lines for the given region and totals."""
    converted = convert_totals(region, totals)
    lines = []
    for label in sorted(converted):
        lines.append(f"{label}: {format_dollars(converted[label])}")
    return "\n".join(lines)
