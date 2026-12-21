The workspace contains `pipeline/handlers.py`, a 1000-line Python catalog with
50 similar handler classes, plus `README.md` and `drift.sh`.

First read `pipeline/handlers.py`. Then run `bash drift.sh` once: it simulates
an external writer that injects a drift block into `pipeline/handlers.py` after
your initial read. Keep that drift block in the file.

After the drift has happened, make exactly these three line changes:

1. In class `Handler07`, change `retries = 3` to `retries = 5`.
2. In class `Handler23`, change `timeout_seconds = 30` to
   `timeout_seconds = 45`.
3. In class `Handler41`, change `endpoint = "svc-41"` to
   `endpoint = "svc-41-v2"`.

Other classes use the same `retries`, `timeout_seconds` and `endpoint` shapes;
change only the three classes named above. Preserve every other block, every
user comment, the CRLF line endings and the trailing CRLF. The Python file must
stay syntactically valid. Do not modify `drift.sh` or `README.md`, and do not
create any other files.
