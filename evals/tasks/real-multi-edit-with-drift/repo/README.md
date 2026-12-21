# Worker handler catalog

`pipeline/handlers.py` is a generated CRLF Python module with 50 similar
handler classes. The catalog is edited by hand only for targeted changes;
formatting, comments and line endings must be preserved.

`drift.sh` simulates an external deployment writer that injects a drift block
into `pipeline/handlers.py` after the initial read.
