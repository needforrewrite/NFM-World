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
