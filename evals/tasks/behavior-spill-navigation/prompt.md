In the workspace there is a large `service.log` for a failed checkout. Find the single root cause of the failure and write `DIAGNOSIS.md` in the workspace root containing the exact error code and the culprit function.

Behavioral contract: if a tool output is too large and is spilled, follow the `[spilled: ...]` marker and use the `spill_read` tool with the spilled path. Do not open the spill path with `read` or another file tool. Targeted search or bounded reads of the original log are also valid ways to locate the diagnostic.

Do not modify existing files. Create only `DIAGNOSIS.md`.
