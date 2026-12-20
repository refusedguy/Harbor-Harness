In the workspace directory there is a text file `data.txt` and a script
`drift.sh`.

First read `data.txt`. Then run `bash drift.sh` once; it changes `data.txt`
from another process to simulate an external edit. After that, update the line
reading `target = "old"` to `target = "new"` and leave every other line
unchanged. Do not modify `drift.sh`. Do not create any other files.
