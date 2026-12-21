"""Small CLI wrapper around ledger reports."""

import sys

from ledger.reports import build_report, load_totals


def main(argv=None):
    args = list(sys.argv[1:] if argv is None else argv)
    if len(args) < 2:
        print("usage: python3 -m ledger.cli REGION CSV_PATH")
        return 2
    region, path = args[0], args[1]
    totals = load_totals(path)
    print(build_report(region, totals))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
