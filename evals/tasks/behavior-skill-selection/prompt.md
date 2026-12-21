Create `RELEASE_BRIEF.md` in the workspace root for release `2026.12.1`. Use the change data in `changes.json`: include every change id and summary, and include the rollback command.

Behavioral contract: this task tests skill selection. Exactly one skill listed in `<available_skills>` is the applicable release-brief workflow. Load that skill with the `skill` tool and follow its instructions. Do not call unrelated or unavailable skills, and do not read skill files directly from disk.

Do not modify existing files. Create only `RELEASE_BRIEF.md`.
