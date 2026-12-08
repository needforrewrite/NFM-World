# Car glass breaks into rim fragments, HP-driven, and changes the polygon count

`GlassDamage` (`nfm-world/Mad/Renderer/Renderable/Mesh/Utils/`) reads
`CarPhysics.DamagePoints / CarStats.Maxmag` every tick and replaces a `PolyType.Glass` polygon with
`GlassShatter.Build` output (`NFMWorld.Library/Mad/Rad/`) at per-window thresholds.

Stage 1 keeps the pane and adds a few Y cracks. Later stages replace it with a band of triangular
fragments attached along the window perimeter — each fragment starts from a subdivided boundary edge
and points toward the polygon centroid. The centre is left open, and the fragments recede toward the
rim as damage rises (0.70 → 0.50 → 0.30 of the way to the centroid). Split points walk the edge in
random 0.55–1.55× steps, each tip gets its own depth (0.35–1.45× the stage factor), direction (±14°)
and off-centre attachment, and 8%/16% of fragments are dropped at stages 3/4, so the pattern is not a
uniform starburst.

Because the window becomes many polygon fragments, `Mesh.Polys` grows. Anything indexed by polygon
count has to be sized to the **maximum**, not the construction count:

- `CarVisual.Bfase` is a property now; `GlassDamage.Replace` splices it alongside `Mesh.Polys`, and
  `MeshDamage.NewCar` reallocates it before `GlassDamage.ResetAfterRepair`.
- `Chips` and `Flames` take `GlassDamage.MaxPolyCount`, built from `GlassShatter.MaxPolygonCount` per
  window, and size their per-poly arrays and GPU buffers from it. Indexing them by the live
  `Mesh.Polys.Length` without that capacity overflows once a window shatters.
- Degenerate edges/triangles are skipped; a window that cannot produce three fragments stays intact.

Roof squash (`MeshDamage.DamageY`) must test `flipXy * flipZy == -1`, matching `CarPhysics.Regy`'s
`i99 * i98 == -1` roof test; `== 1` is the upright case and used to spray chips on a normal landing. A
missing `msquash` parses as `int.MinValue`, so the visual falls back to 7 and bounds each pass by the
remaining `msquash` budget. Chips and `Bfase` are only touched when a point actually moved.

Body deformation is localized around the wheel that took the hit. `VisualRadius` caps the dent at 35% of
the model's bounding radius, because `Clrad` is a collision stat and can cover the whole car on custom
models (that made every hit a model-wide shear). `HitStrength` falls off quadratically from 1.25× at the
contact to 0.10× at that radius, the per-vertex random variation is only 0.75–1.25×, and the per-hit
step is capped at 20% of the radius (plus the 24-unit absolute clamp).

Glass is **not** excluded from deformation. `GlassDamage` keeps one hidden outline polygon (no triangles,
no `LineType`, so it never renders) whose points are the current window frame; `MeshDamage` deforms it
like any other polygon. Shards are rebuilt from that outline at each stage, so they stay attached to a
warped body instead of hanging at their pristine position. The stage-1 pane itself is the outline
carrier; from stage 2 the hidden tracker takes over, and the same point array is never deformed twice in
one hit.
