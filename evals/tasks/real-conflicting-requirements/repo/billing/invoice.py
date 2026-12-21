"""Invoice totals built on top of the formatting helper."""

from __future__ import annotations

from billing.format import format_amount


def render_line(item: str, cents: int) -> str:
    return f"{item}: {format_amount(cents)}"
