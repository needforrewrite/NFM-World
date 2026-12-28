---
name: editor-harness-in-a-worktree
description: "The Sx harness can run the real editors in 3D; captures of a worktree run are in that worktree's git directory."
metadata:
  node_type: memory
  type: reference
---

Scripts write to `../../.git/sx-…`. In a git worktree `.git` is a file, so the harness follows it: look for captures in
`$(git rev-parse --git-dir)/sx-…`.

Viewport features (gizmos, ghosts, picking, camera) can be verified without the user: a script with `"scene": true` runs
the real editor in 3D with in-process input. The first run found three bugs that builds, unit tests and layout captures
had missed: framing put the camera underground, framing ignored the panels, and hitbox squares were covered by arrows.

Point at controls by `target` or `label`, not by pixel. Pixel clicks went stale unnoticed in `stage-editor-piece-colors`.
