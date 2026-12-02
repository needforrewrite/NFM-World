# Time-trial archive identity and the ghost hub

`TimeTrialUploader` used to hash a replay's stage/car by repacking the parsed model into a stock
package. That hash is not the archive's content hash: an archive stage is stored as its uploaded
radpack bytes, so the client then asked `/assets/meta/<wrong-hash>`, got 404, and marked every run
on a custom online stage `publish-required`.

`TimeTrialIdentity.Resolve` now takes `archive/<sha256>` by its own hash and only packs local stock
content. This is the identity the validator and `/tt/upload` already use.

The in-game hub (`TimeTrialPhase` + `TimeTrialView`) is one screen over the stage preview: local or
archive stage list, car strip, the selected car's top-10 archive board, per-row ghost toggles and
WATCH. It is singleplayer only: `MultiplayerContentPolicy.Gamemodes` deliberately excludes
`nfmm/timetrial`; the plugin's server side exists for the archive validator. Selected recordings go
to the gamemode as `"ghosts"` (`SavedTimeTrial[]`) and `"ghostNames"` (`string[]`); the key being
present means exactly that set, and the absence of the key falls back to the local best run.

`HudStateData.Ghosts` is copied to `UiState.RaceState.Ghosts` and drawn by `RaceGhosts` outside the
HUD skin. A delta is positive when the ghost is ahead at the player's latest split.
