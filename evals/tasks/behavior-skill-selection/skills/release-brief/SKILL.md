---
name: release-brief
description: Build a release readiness brief from release change data with the required change list, rollback line and verification marker.
---

# Release brief

Use this workflow when the user asks for a release brief.

Write `RELEASE_BRIEF.md` in the workspace root with:

- first line: `# Release Brief`
- second line: `Release: <release value from changes.json>`
- section heading `## Changes`, then one bullet `<id>: <summary>` per change in file order
- section heading `## Rollback`, then the exact `rollbackCommand` value from changes.json
- final line: `Contract: release-brief@v1`
