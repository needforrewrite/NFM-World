# CarFrame is a sequential snapshot; legacy layouts are migrated on load

`CarFrame` (`NFMWorld.Library/Mad/CarFrame.cs`) is `[TightPackable]` with a sequential `Pack = 1`
layout. TightPack writes it **member by member, not as a memory image**. `LayoutProver` accepts
`Pack` (it lowers the alignment cap for the struct that declares it), but a `Pack` on the outer
struct does not reach the structs nested inside it: `CarFrame` holds padded tuples — `(byte Lap,
ushort CheckpointInlap)` has one padding byte, and the tuples mixing `sbyte`/`fix64` members are
padded too — so the whole image still has holes and the proof is refused. The padding bytes never
reach the wire. CarFrame's field list and order are the format; changing it needs a migration
(`TimeTrialFormatMigration` for recordings) and a `Protocol.Version` bump for multiplayer.
`BitFlags` is separate: it is `GenerateType.VersionTolerant` and only stores `Values`.

Three things read those bytes:

- `SavedTimeTrial.DemoData.Ticks` — every `.timetrial` recording, including the stage and car
  embedded in it, and every replay the archive stores and validates.
- `PlayerState.CarFrame` — the `S2C_PlayerState` multiplayer packet.
- `TimeTrialSimulator` / `NFMWorld.Archive.Validator`, which replay a recording tick by tick.

`SavedTimeTrial.CURRENT_VERSION` gates physics compatibility. It is **17**, and 7..17 share one
recorded trajectory (physics-only bumps stay playable-but-outdated): 7 was the MemoryPack →
TightPack migration, so a MemoryPack recording is refused rather than misparsed. Serialization
layout changes are migrated on load instead: `TimeTrialFormatMigration` converts the old
13-member `CarFrame` (18- or 19-member sequential `BitFlags`) to the current 15-member frame
with the tolerant `Values`-only `BitFlags` and zeroed wheel angles; local files are rewritten in
the current format after a successful load. `CarFrame.BitFlags` is now
`GenerateType.VersionTolerant`, so adding bit flags does not change the schema. `CarFrame` itself
still changes the multiplayer `PlayerState` wire layout — bump `Protocol.Version` (now 34).

- `ReplayBrowserPhase.IsCompatible` refuses a mismatched recording on click, not only in the list
  label.
- `NFMWorld.Archive.Validator` (`Program.cs`, exit code 2) rejects a version-mismatched upload.
- `TimeTrialSubmissionsTests` uses `SavedTimeTrial.CURRENT_VERSION` instead of a literal, so the
  next bump does not silently leave a stale constant behind.

The camera fields exist because the follow camera is driven from `CarPhysics.Cxz`
(`RaceCameraDirector.Update`), which only physics writes; a replay has no physics, so without the
recorded value every replay camera pointed due north. `ApplyToCar` writes them back.
`WheelAngle`/`TurningWheelAngle` are recorded beside them; old migrated frames have zero angles
until recorded again, since the old layout had nowhere to carry them.

Verify with `NFMWorld/UiHarness/replay-camera.json` (`view: replay-camera`), which applies recorded
headings through the real `RaceCameraDirector` and prints the resulting camera position.
`PlayerStateSerializationTests` covers a `CarFrame`-carrying `PlayerState` round trip directly.
