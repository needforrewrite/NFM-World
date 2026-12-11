# Ramps are one-sided slabs; the lift divider comes from the model's `zy`

`BoxRamp.resolveCollision` (`phy-angled-physics/com/radicalplay/nfmm/BoxRamp.java`) snaps only
`0 < zTmp < 200`, and `Mad.java` applies `scy -= zTmp / f_70` only on that side. A wheel on the
other face is left exactly where it is, so a car crossing a thin side-ramp plate keeps moving
until it reaches the positive side, where the deep `zTmp` produces the big kick. That crossing is
the "launch" a tside formation produces; snapping the visible face early removes it.

The port diverged in two places, both fixed in `CarPhysics.PhyTrackPieceCollision` / `ShapeRamp`:

- **Divider source.** The original divides by `1 + (50 - |trackers.zy|) / 30`. For an `xy` (side)
  ramp `trackers.zy` is **0**, so `tside`'s `xy(60)`/`xy(30)` use 2.667, not 1 / 1.667.
  `ShapeRamp` now carries `OriginalZy` alongside the effective `TrackersZy`.
- **Plane fit.** NFM set `isWheelGrounded` for every ramp hit, including the no-op contact on the
  non-snapping face. The terrain plane fit then turned/positioned the car with the plate, so it
  never crossed to the positive side. Now only `zTmp > 0` (the acting face) feeds the fit; the
  contact/grip counters still use `zTmp > -30` as the original does.
- **Mesh ramps** (editor pieces with `mtri`/hull collision): the vertical snap distance is
  projected onto the triangle normal (`* groundness`) before dividing, and the divider clamp is 1,
  not 4. The old `min 4` made mesh ramps 4–12× weaker than a box ramp.

`CarPhysicsRampTests.ShapeRamp_UsesTheModelTiltAndOnlySnapsThePositiveFace` pins the tside box.
This changes physics: `SavedTimeTrial.CURRENT_VERSION` is 16. Old runs stay playable from their
frames but are outdated/unranked, and the archive refuses older uploads.
