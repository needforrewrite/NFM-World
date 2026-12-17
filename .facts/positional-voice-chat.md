# Positional in-race voice chat

Voice rides the GM race transport (ENet/WebRTC), never the lobby WebSocket. The GM relays
Opus frames unchanged: identity is stamped server-side, then only length/sequence/rate,
the chat-mute gate and an 18000-unit distance cull run before fan-out outside ChatLock.
Gain, pan and distance attenuation are client-side (FAudio spatial matrix + managed gain on
desktop, HRTF PannerNode with rolloffFactor 0 in the browser).

RNNoise comes from the `Rnnoise` package source (uwx/Rnnoise.net), added as the `Rnnoise/`
git submodule with a ProjectReference because the package was not on nuget.org at the time.
Its natives are built by that repo's `scripts/build-native.*` into
`Rnnoise/artifacts/native/{rid}/native/`; `nfm-world/NFMWorld.Game.csproj` copies the
host/publish RID's `rnnoise.dll`/`librnnoise.*` beside the game and links the browser-wasm
archive when present. Swap to the NuGet PackageReference once `Rnnoise` is published.
Denoise failure (missing native, trimmed publish) is fail-open: one warning, voice continues.

Server voice-mute reuses the chat mute: lobby `/mute`/`/temp-mute`/`/unmute` push
`Lobby2RaceServer_VoiceMute` to the GM (`/voice-mute`), which stamps `Muted` on the roster
snapshot, posts a system race-chat line states commands come from lobby chat, and sends
`S2C_VoiceServerMute` to that client (also on attach when already muted). Client-side
per-player mutes persist accounts in `voice_muted_accounts`; guests are session-only.
Activation is PushToTalk (Key.B default), VoiceActivity (RMS + hangover + pre-roll), or
AlwaysOpen. Spectators may speak; bots never do.

Known limits: no two-client end-to-end run was done in the introducing session (dev-stack
manual pass still owed); the browser head was compile-checked with `-p:NfmwBrowser=true`
on the game project but not published/run (no .NET 12 SDK locally:
`scratch/dotnet12` absent), and its `browser-wasm` RNNoise archive needs
`Rnnoise/scripts/build-native.sh browser-wasm` output present at publish time.

Device enumeration: `SettingsMenu.VoiceCaptureDevices` is only wired while a race
VoiceService lives, so menu settings enumerate through a transient capture in
`SettingsMenu.GetVoiceDevices()` (1 s cache; the Audio-tab dropdown reads it live).
Duplicate SDL device names are numbered (`Name (2)`) in `SdlVoiceCapture.DisplayNames`
and Start matches on the display name, since selection is name-keyed. Browser labels
only exist after a getUserMedia grant: `BrowserVoiceCapture.Devices()` kicks off JS
`enumerateDevices()` (plus a devicechange listener) and the dropdown picks labels up
within the cache window; a stored browser device name that no longer resolves retries
capture with the default microphone instead of failing silent.

Voice codec is native-first: `VoiceOpusEncoder/Decoder` (`VoiceCodec.cs`) P/Invoke the
`libopus` NuGet package's per-RID binaries (win/linux/osx x64+arm64; excluded for
browser-wasm where Concentus serves), falling back to Concentus when the native library
cannot load. The package copies binaries to `runtimes/{rid}/native/` (flat beside the exe
in RID publishes), which default probing misses, so `NativeOpus` registers a
`SetDllImportResolver` for its declaring assembly that probes flat and `runtimes/{rid}/
native/` (musl folders included on Linux); it returns Zero for other libraries. In the
single-file publish, `opus`/`libopus` join the `KeepPathLoadedFilesOutOfSingleFile`
exclusion so the DLL stays loose beside the exe like rnnoise. Music track encoding
(`OpusTrackEncoder`) remains Concentus because it needs the Ogg muxer.

The picker's default entry is the literal "Default microphone" (also the persisted
default `VoiceDevice`); it maps to SDL_AUDIO_DEVICE_DEFAULT_RECORDING = 0xFFFFFFFE.
0xFFFFFFFF is the default PLAYBACK device — opening it as a capture stream fires the
callback but delivers zero bytes (verified by probe). Do not "fix" the constant to
uint.MaxValue.

Provider switch: voice codec now uses uwx/Opus.net (`Opus/` submodule +
ProjectReference to `Opus/src/Opus/Opus.csproj`, same fallback pattern as Rnnoise
because the Opus.Net NuGet was not yet published) instead of the third-party `libopus`
package and the hand-written P/Invoke/resolver, both deleted. Opus.Net's own resolver
maps `opus` to `__Internal` on wasm; the browser head links
`Opus/artifacts/native/browser-wasm/native/libopus.a` via NativeFileReference when
built (needs an Emscripten toolchain; absent locally, so browser currently falls back
to Concentus). Desktop natives are built by `Opus/scripts/build-native.*` per RID and
copied flat by the exe head like rnnoise. Swap ProjectReference for the Opus.Net
PackageReference once published, then the head copy items and browser NativeFileReference
can be deleted (package targets handle both).

Both codecs are NuGet packages now (submodules removed): `Rnnoise` 0.0.0-ci.7 and
`OpusCodec` 0.0.0-ci.10 (the Opus.Net id was taken; assembly/namespace stay 'Opus').
Package `runtimes/{rid}/native` assets load via deps.json probing in dev/test and
publish normally; their buildTransitive targets add the browser-wasm/wasi-wasm
NativeFileReference, so the hand-written head copy items (exe Content, browser
NativeFileReference, test flat copies) were deleted. The exe's single-file exclusion
still lists rnnoise/opus/libopus filenames - harmless if the assets bundle instead.
Local nuget-cache-only 0.1.0 folders exist but are NOT published; pins are the ci
versions above.

Sequence numbers are capture-time, not transmitted-frame counts: the sender increments
per captured frame even while the gate is closed, and the receiver jitter buffer stalls
its playhead (no PLC advance) when nothing is buffered, resyncing if a frame arrives
behind the playhead into an empty buffer. Counting only transmitted frames on the
sender while the receiver PLC-advanced during silence desynced the sequence spaces
permanently (both advance at frame rate, gap never closes) - voice died after the
first PTT/VAD pause.
