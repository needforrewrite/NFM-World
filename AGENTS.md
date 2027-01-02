# Agent instructions — NFM-World

Keep guidance short and actionable. Reference files and patterns below when making changes.

DO NOT write PowerShell or shell scripts for code-editing tasks. ALWAYS use the code-editing tools available to you.

Comments written by AI should be short and succint and not overused. Do not overdescribe things or explain why the code
does what it does unless it could be confusing to a future maintainer, and keep it concise. Don't add comments for
bugfixes unless they're so confusing there's a likelihood of them being reverted.
Don't reference Claude Code/Copilot projects in comments as it's likely other maintainers won't have context for them.

NFM World is a custom game engine and game written in **C#**, targeting `net11.0`. Everything — UI, gamemodes, AI — is
C#; there are no Lua or Luau code paths in the main tree any more. Older comments and docs still mention them — see
[Agent working guidelines](#agent-working-guidelines) for which references are stale and why.

Where possible, put "memories" in .facts and update .facts/MEMORY.md. Do not commit repo or user secrets to the .facts
directory. Remove outdated facts when they become irrelevant.

## Layout

| Path | Role |
|---|---|
| `NFMWorld/` (`NFMWorld.csproj`) | Desktop **exe**. `WorldGame.cs` (main loop, entry point), `WorldGame.Recovery.cs`. Imports `Plugin.Plugins.targets` so plugin output lands beside the binary. |
| `nfm-world/` (`NFMWorld.Game.csproj`) | The game body as a **library**: `Mad/` (gameplay, physics, menu), `UI/` (views, HUD, renderer), `Backends/`, `Content/`, `Renderer.cs`. `OutputType=Library` so the browser and tests can reference it. |
| `NFMWorld.Browser/` | Browser head (`Microsoft.NET.Sdk.WebAssembly`), `browser-wasm`. Mirror of the exe. |
| `NFMWorld.Browser.Preview/` | The asset-preview head, deployed at `/preview/`: `NFMWorld.Browser` cut down to WebGPU + one radpack. See its README and **Preview head** under Build / run. |
| `NFMWorld.Library/` | Backend/game systems: gamemodes, physics (`Mad/`), stages, HUD data, VFS (`TheVFS`), plugin loader/sandbox. AOT-compiled shared library for the native hosts (except `browser-wasm`). |
| `NFMWorld.Library.Base`, `NFMWorld.Math` | Small shared primitives (logging, arrays, fixed-point helpers). |
|`NFMWorld.UI.CodeEditor/`|`CodeEditor`, a C# port of gpui-monaco (Monaco-like editing, Monarch highlighting). See **Code editor** under Text fields.|
|`NFMWorld.UI/`|The UI framework itself: Yoga-backed `Component`/`Node`, `Styles`, Sx (`Sx/`), focus/keyboard/mouse, `NodeDebugger`.|
|`NFMWorld.UI.StyleGenerator/`|Source generator for `[Style]` structs: `Over`, `Unset`, `Resolved`, equality and the `Sx.Styles`/`Sx.TextStyles` parameters.|
| `NFMWorld.DriverInterface/` | `IGraphics`, `IGraphics3D`, keys, `TheGraphics`, `DummyBackend`. The platform-neutral surface the game draws against. |
| `NFMWorld.Graphics.Abstraction` | Backend-neutral GPU API (`IGraphicsDevice`, `ICommandBuffer`, pipelines, buffers). |
| `NFMWorld.Graphics.OpenGL` | ANGLE/GLES backend (the non-Windows default). `NFMWorld.Graphics.DesktopGL` — desktop core GL. `NFMWorld.Graphics.D3D11` — the Windows default. `NFMWorld.Graphics.WebGPU` — wgpu-native v29 through `Maxine.Silk.WebGPU` on Windows/macOS/Linux, Dawn's `emdawnwebgpu` in the browser (default there when the page has a device). Each has a `.Smoke` harness. |
| `NFMWorld.Platform.SDL3`, `NFMWorld.Platform.WebGL`, `NFMWorld.Platform.WebGPU` | Window/input layer, plus the browser's WebGL2 shim and the browser's WebGPU shim (`net12.0`: Emscripten port library + `nfmw_*` C forwarders). |
| `NFMWorld.ShaderCompiler*` | HLSL → SPIR-V → cross-compiled bundles, at build time. |
|`NFMWorld.Gamemode.Pvp`, `.TimeTrial`, `.Hostile`, …|Gamemode **plugins** (see below).|
| `NFMWorld.Ai.Classic`, `NFMWorld.Ai.ElStupido` | AI **plugins**. |
| `NFMWorld.Server.Game`, `.Server.Lobby`, `.Server.SharedMemory` | Dedicated server, `RaceOrchestrator`. |
| `NFMWorld.Archive`, `.Archive.Test`, `.Archive.Validator` | Account/asset server (ASP.NET Core + SQLite) and its out-of-process validator. See [Archive server](#archive-server). |
| `NFMWorld.Multiplayer.Base`, `NFMWorld.Api`, `NFMWorld.Sentry`, `NFMWorld.CrashReporter` | Transport, HTTP API, telemetry, crash reports. |
| `NFMWorld.Multiplayer.ENet` | Fully managed port of the ENet-CSharp fork (host/peer/protocol, UDP via `System.Net.Sockets`). No native `enet.dll`. |
| `Microsoft.UI.Reactor.Yoga` | Yoga layout binding. |
| `NFMWorld.Reactor.ObservableCollections` | `ObservableUnlimitedArray<T>`, `ClientStage` observes these. |
| `CasCore/` (submodule) | The plugin sandbox. |
| `SignalsDotnet/` (submodule) | The Sx signal library. A fork on `uwx/SignalsDotnet` branch `nfmw`, carrying the subscription-leak fix described under [Fine-Grained Reactive UI](#fine-grained-reactive-ui-sx). |
| `Apos.Shapes/` (submodule) | 2D shapes and SVG rendering (Classic HUD, `ShapeSvg`). |
| `Maxine.Silk.WebGPU/` (submodule) | Hand-maintained WebGPU bindings — C# for `webgpu.h`/`wgpu.h`/`dawn-webgpu.h` plus the `wgpu-native` v29 binaries — published as `Maxine.Silk.WebGPU*`, namespace `Maxine.WebGPU`. It owns what the generator cannot know; see *WebGPU* under Graphics & audio. Regenerate it with `tools/SilkGenerate`, never by editing `*.gen.cs`. |
| `HoleyDiver/` | Offline polygon triangulator used by the RAD asset pipeline. |

Key characteristics:
- **Fine-grained reactive UI in C#** (`NFMWorld.Reactor.Sx`, backed by `SignalsDotnet` and Yoga). See
  [Fine-Grained Reactive UI](#fine-grained-reactive-ui-sx).
- **Shader pipeline**: `data/shaders/*.fx` compiled at build to C# bundles (HLSL + GLSL + merged reflection). No
  `.fxb`, no `fxc.exe`, no wine.
- **Fixed-point math** (`FixedMathSharp`) for deterministic physics.
- **Virtual file system** (`Maxine.VFS`, via `TheVFS.VFS`) — every game file read goes through it.
- A Blender-based asset pipeline using the proprietary **RAD 3D** car format.

- **Build / run** (`net11.0`; the shader task needs `dotnet build`, not MSBuild.exe):
  - Solution: `dotnet build nfm-world.slnx -c Debug`
  - Game only: `dotnet build NFMWorld/NFMWorld.csproj`
  - Dev servers: `dotnet build NFMWorld/NFMWorld.csproj -c DebugDevServer` — Debug with the baked
    lobby/archive endpoints pointed at `lobby-dev.nfmw.net` / `dev.nfmw.net` instead of loopback.
  - Run: `dotnet run --project NFMWorld/NFMWorld.csproj`
  - Publish is **trimmed** (`PublishTrimmed` in `NFMWorld/NFMWorld.csproj`, so the release workflow
    needs no flag; `-p:PublishTrimmed=true` is global and breaks the netstandard2.0 analyzers'
    restore). Plugins are loaded from `data/` into their own `AssemblyLoadContext`, so the trimmer
    cannot see what they call: `PluginTypes.linker.xml` roots the plugin API and the facades a plugin
    binds against, and `NFMWorld/PluginSandbox.linker.xml` roots the framework surface CasCore's
    name-bound sandbox admits. A trimmed win-x64 publish is ~103 MB against ~245 MB untrimmed.
  - Tests: `dotnet test --no-build` from the solution root, or from a test project folder.
  - Browser: `dotnet publish NFMWorld.Browser/NFMWorld.Browser.csproj -c Release -p:NfmwBrowser=true`
    (it sets `browser-wasm` itself). The property cannot be set in the csproj: it has to reach
    referenced projects, and only a command-line property does. **Only this build needs the .NET 12
    nightly** (`12.0.1xx` + the `wasm-tools` workload); everything else stays `net11.0` on the GA
    SDK, and a `net12.0` project may reference `net11.0` ones. Exactly four projects target
    `net12.0`: the head and the three that build a native archive
    (`NFMWorld.Platform.SDL3.Browser`, `NFMWorld.Platform.WebGL`, `NFMWorld.Platform.WebGPU`). The nightly gates the Emscripten
    packs on `VersionGreaterThanOrEquals('$(TargetFrameworkVersion)', '12.0')`, so a `net11.0`
    project under that SDK silently gets an empty `EmscriptenSdkToolsPath` and builds nothing.
    To get that nightly locally without replacing the machine's SDK, run
    `dotnet-nightly-local`'s `install.ps1` into `scratch/dotnet12` with `-Channel 12.0.1xx
    -Workloads wasm-tools -NoGlobalJson`, then invoke `scratch/dotnet12/dotnet.exe`. `-NoGlobalJson`
    matters or every `dotnet` command in the repo starts resolving the nightly. CI pins the exact
    version instead (`web.yml`). See `.facts/dotnet12-nightly-local-sdk.md`.
  - The head sets `WasmRunWasmOpt=true`, so a release publish runs Binaryen `-O2` over the composite
    R2R image. It is on the composite only — `PublishReadyToRunComposite=true` puts all app code in
    one image, so **1 `wasm-opt.stamp` of 144 is correct**, not a failure. It buys -4.7% image size
    and roughly -5% tick time (icache, not a compiler win) and cannot touch the ~1.2-1.45 ms
    per-frame floor, which is main-thread UI/layout. Pass `-p:WasmRunWasmOpt=false` for fast local
    iteration. Timing methodology and the cross-tab trap: `.facts/wasm-opt-and-browser-tick-timing.md`.
  - The head runs on **CoreCLR**, not Mono: `UseMonoRuntime=false` plus
    `PublishReadyToRun(+Composite)`. That is what gives it a collectible `AssemblyLoadContext`
    (Mono wasm has none, so a gamemode plugin never unloaded) and real AOT. `RunAOTCompilation`,
    `WasmStripILAfterAOT`, `WasmDedup` and the jiterpreter switch are Mono concepts and are gone;
    so is the gsharedvt signature-mismatch workaround they existed for.
  - **Wasm exception handling is not optional**: CoreCLR refuses `WasmEnableExceptionHandling=false`,
    so the module links `-fwasm-exceptions` and every native archive has to be built that way too.
    libopenmpt is the one archive that throws — `native/build-libopenmpt.sh` rewrites upstream's
    `DISABLE_EXCEPTION_CATCHING=0` and asserts the archive's personality symbol. A legacy archive in
    this module does not fail to link either: it crashes `wasm-ld` in instruction selection, on
    whichever function happens to have a landing pad. Dawn's `emdawnwebgpu` is compiled
    `-fno-exceptions` (upstream's own flag for the package), so it emits no landing pads and needs
    no rewrite; that flag is load-bearing, not a preference.
  - The emscripten cache must stay the workload's **Cache pack**
    (`WasmCachePath=$(EmscriptenCacheSdkCacheDir)`). Emscripten resolves system libraries with
    `os.path.relpath` against the SDK tree, so a cache on another drive throws "path is on mount
    C:, start on mount W:" the first time one is missing; the pack's copy is complete and prebuilt
    (`sysroot_install.stamp` included), and the SDK freezes it only while it is that directory.

- **Compile symbols**: `ANGLE` is defined in the game project and the backends; `WEB_AUDIO` is set only by the browser
  head (which passes `NfmwBrowser=true` through its references). Keep both when touching compilation logic.

- **Don't** remove or flatten the MSBuild platform conditionals, or the `RuntimeIdentifier != 'browser-wasm'` guards
  that keep `PublishAot`/`NativeLib` off in the wasm head.

- **`WorldGame.cs` is shared with the browser head, which links only some of the exe's files.** A
  desktop-only member it calls has to be a `partial` method whose implementation sits in an
  unlinked file (as `RunSxHarness` does in `WorldGame.SxHarness.cs`), because a plain call there
  fails the browser build with `CS0103`. The same applies to anything else the browser head adds to
  its `Compile` group.

- **Browser asset preview.** `index.html?hash=<sha256>` boots one archive radpack instead of the game:
  `preview=stage|model` picks the view (an unknown value falls back to the radpack's own kind) and
  `archive=<url>` names another host. `main.js` parses the query and hands it to `[JSExport] SetPreview`,
  since wasm `Main` is parameterless; `Program.Main` then runs `BackendGameSparker.LoadForPreview` — content
  roots and `error_mesh` only, no model directories, no plugins, no Sentry — and
  `WorldGame.LoadContentPreview`, which is `LoadContent` with `GameSparker.LoadPreview` setting the root to
  `ArchivePreviewPhase` instead of `MainMenuPhase`. The phase downloads the radpack through
  `ArchiveContentClient` and loads it from those bytes, because a preview may name a host other than the
  baked `ArchiveEndpoint`; that means a stage enters through an explicit `StageLoader` (`stageData:` skips
  the download branch) and a model through `EditorObject(rad, showCollision: false)` in a `Scene` under an
  orbit camera (left-drag, wheel). `WorldGame.Initialize` still runs: it creates the Apos renderer and the
  `UiRenderer` that pumps `LoadingWork`, which every `await LoadingWork.NextFrame` in the phase needs.
  Failures land in the phase's own dialog; the browser build has no ICU, so it formats exception text
  itself rather than showing a framework resource key. The archive's own pages link into it: see **Preview in 3D**
  under [Archive server](#archive-server).
- **Preview head (`/preview/`).** `NFMWorld.Browser.Preview` is the same preview, built as its own head so the
  archive's 3D frame does not pay for the game: WebGPU only (a page without it redirects to `../index.html`
  with the same query), no menus/ImGui/dev console/audio/plugins/HTTP client, one font, and shader bundles
  that carry only the browser's WGSL. Build it with `-p:NfmwBrowser=true -p:NfmwPreview=true`; `NfmwPreview`
  defines `NFMW_PREVIEW` in the game project (compile-time cuts at the roots that named the cut subsystems) and
  switches the shader compiler to its browser-only flavour. `?preview=timetrial&replay=<id>&archive=<url>` downloads `/tt/replay/{id}` and plays it in `ReplayViewerPhase` as the root phase (BACK restarts it, there is no phase to pop to); the full head takes the same query. Clean publish is ~6.9 MB gzip of `_framework` plus
  a 1 MB data zip, against ~31 MB gzip for the full build's composite and native module alone. The page starts
  the runtime, the WebGPU device, the data zip **and the radpack fetch** together; `PreviewFetch` hands the
  game the response the page already has. It also answers the archive's `thumbnail=1` capture and
  `thumbnail-editor=1` editor protocols; both heads use the same `stage-thumbnail-editor.js` and
  `preview-thumbnail.js`, which the preview csproj copies at publish instead of holding a second copy.
  `NFMWorld.Browser.Preview/README.md` lists every cut and how to find
  what is still linked (`--dump-dependencies`); `web.yml` publishes it after the full build, into `site/preview`.
  Code the preview must not reach goes behind `#if NFMW_PREVIEW`, or, in a library the heads share, behind a
  `FeatureSwitches` property the head turns off with a `RuntimeHostConfigurationOption`.
- **Boot payload.** `pack_data.py` builds `data.boot.zip` (everything but music) and `data.music.zip`; the head
  fetches the boot archive and mounts it into MEMFS, and music is range-read per track. **Boot is deflated and music
  is stored** — 15.3 MB → 9.9 MB for the boot half falls out of MSDF atlases compressing like text, and the C#
  `ZipArchive` inflates entries on read anyway; a deflated *music* entry could not be seeked into, so one track would
  mean downloading all 126 MB. Don't "simplify" that to one compression setting. `index.html` preloads the archive
  and **modulepreload**s `main.js`'s whole import graph — `_framework/dotnet.js`, `audio.js`, `http.js`. Without the
  modulepreloads the graph is discovered a hop at a time (`dotnet.js` only once `main.js` has parsed), and
  `audio.js`/`http.js` are `await import()`ed *after* `getAssemblyExports`, so they landed at ~9 s under a 150 ms RTT
  instead of parse time. A modulepreload is reused by the later `import`, so nothing is fetched twice; `rel="prefetch"`
  would not be reused and must not be substituted. The runtime's own `dotnet.native.<hash>.js` / `dotnet.runtime.js`
  are still discovered inside `dotnet.create()` and cannot be named statically (content-hashed). The transfer that
  dominates a cold boot is the runtime, not the archive: prod sends the R2R composite wasm at ~17.6 MB / ~2.1 s, so
  measure any boot change against `https://play.nfmw.net`, never a local `serve.py` — that server negotiates no
  compression and reports wasm ~112 MB instead of the ~40 MB the deployed site's gzip actually costs.
- **Loading screen.** `#boot` in `index.html`, driven by `bootStep`/`dismissBoot` in `main.js`; its logo and font are
  copied from the game data at publish. `Main` blocks the page, so animate only `transform`/`opacity` there.
- **Browser saves.** The write root (`/tmp/nfmw`, MEMFS) would die with the page, so the browser head
  snapshot-syncs it to IndexedDB (`nfmw-save-v1`): `main.js` preloads every record into the write root
  (`Program.RestoreWriteFile` → `BrowserBoot.RestoreWriteFile`) after `MountAssets` and before `Main`,
  and `Program.FlushWrites` drains `BrowserBoot.DrainWriteDelta` (length+mtime diff over the whole
  write root, `.tmp-` atomic temps excluded) back into it — every 30 frames from `Tick` and once more
  on `pagehide`. That covers everything written through the VFS write root: settings, account token,
  menu history, car colours/wheels, time-trial recordings + submission queue, editor saves and the
  archive content cache (`cache/archive` under the write root). Direct `System.IO` under the process
  cwd still blackholes — `ModelEditor` routes its reads/writes through the VFS on browser
  (`ReadModelText`/`WriteModelText`) for exactly that reason; don't add new direct-IO save sites.
  `BrowserBootWriteSyncTests` pins the delta logic. Known limit: a write made <0.5 s before a hard
  kill (no pagehide) can be lost; a normal refresh/close cannot.

---

## UI (Sx + Yoga)

The UI is C#. A phase builds its own tree (`BasePhase.BuildUi()`), and `nfm-world/UI/UiRenderer.cs` mounts whatever
the phase stack puts on top (`ShowPhase`/`HidePhase`). There is no router and no separate frontend build step.

- **Views**: `nfm-world/UI/Routes/` (`MainMenuView`, `MainMenuIntroView`, `GarageView`, `RaceHudView`) and
  `nfm-world/UI/Components/` (`Button`, `GlassCard`, `ClassicHud`, `SettingsView`, `PauseMenuView`).
- **Framework**: `NFMWorld.UI/` — `Component`, `Node`, `Styles`, `TextStyles`, `FocusManager`,
  `KeyboardNavigation`, `Sx/`, plus the base `View`/`Text`/`Image`/`TextInput` in `NFMWorld.UI/Components/`.
- **Yoga config** (`NFMWorld.UI/Component.cs`): `UseWebDefaults = true` plus `FixFlexBasisFitContent`. The defaults
  live in `Styles.Resolved` (`NFMWorld.UI/Styles.cs`): `FlexDirection.Row`, `Align.Stretch`, `Position.Static`,
  `BoxSizing.BorderBox`, `Display.Flex`, `PointerEvents = true`; `flexShrink` comes from Yoga's web default (1).

### Text fields

`TextInput` (single line) and `TextArea` (multiline) share one clipboard. The game wires it once in
`WorldGame.Initialize` (`TextInput.DefaultGetClipboardText`/`DefaultSetClipboardText` → `SdlWindow`), so a field needs
no per-instance wiring; a field-level `GetClipboardText`/`SetClipboardText` still overrides it. SDL's emscripten video
backend implements no clipboard, so on the browser SDL falls back to its own in-process one: copy/paste works inside
the game, not against the browser's system clipboard.

Both controls have Ctrl+A/C/X/V, selection keys and a right-click menu (Cut/Copy/Paste/Select All). The menu is one
shared component, `TextEditContextMenu` (`NFMWorld.UI/Components/`), parameterised by four callbacks and three
capability probes, so the two editors cannot drift; each owner's keyboard shortcuts call the same methods the menu
does.

|Gotcha|Rule|
|---|---|
|Menu is a child of the field|it is an absolutely positioned child so it follows the field, which means a press on it would otherwise reach the field's own handler and re-open it. The menu and its rows call `StopPropagation`, and a secondary press on the field does too or a dialog backdrop that dismisses on press closes the menu as it opens|
|Menu geometry is unscaled|`Styles` lengths are multiplied by `G.Scale` at layout, so `TextEditContextMenu.ShowAt` divides the press position and the visible region by the scale. `Height` must include the border, or the placement clamp lets the menu hang 2px past the edge|
|Menu placement is clamped|to the owner's `ScissorRect`, so a field at the bottom of a dialog opens a menu that is still fully visible|
|Menu is viewport-anchored|`TextArea` is a scroll container, and an absolutely positioned child of one both slides with the content and adds its height to the scroll extent. The menu sets `Component.IgnoresScrollOffset`, which makes paint use the unscrolled origin and drops it from `UpdateScrollExtent`. **The off-screen cull in `PaintChildren` must use that same origin** — testing against the scrolled one culls the popup as soon as the container scrolls, and every layout assertion still passes while nothing paints (`IgnoresScrollOffset_PopupStaysPaintedAfterScrolling` covers it)|
|Menu enabled state|is recomputed every frame while open (`GameTick`), so it tracks typing and selection. A disabled row still swallows the press|
|Right-click keeps the selection|the caret only moves when nothing is selected, so Cut/Copy act on what the user had, and Paste lands at the click point otherwise|

### Code editor

Stage code and model `.rad` code use `CodeEditor` (`NFMWorld.UI.CodeEditor/`, namespace
`NFMWorld.Reactor.CodeEditing`); `TextArea` stays for plain multiline fields. It is its own assembly because
`PluginTypes.linker.xml` roots all of `NFMWorld.UI`; don't move it there. The directive grammars, completion,
hover, signature help and diagnostics are in `nfm-world/UI/CodeEditing/`, which must not depend on the rest of the
game (the test project links it). Hosts call `ConsumeHandledKey` before acting on Escape, because a phase sees every
key after the UI does. A new stage or `.rad` directive needs a `DirectiveCatalog` entry, or the editor flags it as
unknown.

### Emoji in chat (Twemoji)

Rendered chat lines (lobby room/match chat, race chat, sender names) go through `EmojiText.Build`
(`nfm-world/UI/Components/EmojiText.cs`): `EmojiSegmenter` splits the string into text runs and emoji
grapheme clusters (graphemes plus a merge pass for ZWJ, skin tones, keycaps, tags and regional-indicator
pairs; a bare © stays text, ©️ is emoji). Emoji become inline Twemoji images (1.25em) in a wrapping
row of word tokens; plain text keeps the single wrapping `Sx.Text` it had before. Word tokens carry their
space as `marginRight` because the text layout trims a trailing space per element.

|Gotcha|Rule|
|---|---|
|Artwork is fetched, not shipped|`EmojiImages` downloads the pinned `@17.0.3` PNGs from jsDelivr at 72x72 (the URL scheme twemoji.js uses) and caches per grapheme in memory; offline or a 404 on both spellings leaves the original text. Attribution for the CC-BY graphics lives in `data/images/emoji/CREDITS.txt`|
|File names|code points as unpadded lowercase hex joined with '-'; the first candidate drops only a trailing U+FE0F (and a U+FE0F before U+20E3), the second drops every U+FE0F — some assets keep a mid-sequence U+FE0F (`2764-fe0f-200d-1f525`), others do not (`1f441-200d-1f5e8`)|
|Load completion marshals to the game thread|bytes decode via `G.LoadImage` only after `await LoadingWork.NextFrame`, like the archive thumbnails; the per-grapheme signal then swaps placeholder → image (or → text if missing)|
|Inputs render emoji too|chat `TextInput`s set `InlineImageSegments` (`EmojiText.AttachToInput`): the framework lays out `InlineImageNode` leaves at a reserved size and swaps the Twemoji in when `EmojiImages.Loaded` fires `RefreshInlineImages`. Caret/selection math in `TextInput` and the scissor-clipped `InputText` already work in laid-out pixels, so image widths (not glyph widths) drive them — see the `InlineSize` branches in `ComplexTextMetrics`/`TextInput`. A `Size == default` segment is plain text|
|Shortcodes convert on send|`:smile:` and `::tada::` in either chat input become unicode emoji via `EmojiShortcodes.Convert` (gemoji alias table, generated into `EmojiShortcodeData.cs`) in the send paths only — the draft keeps the code while typing, like Discord. Unknown codes and ordinary colons pass through|
|Custom smilies|the 87 codes from the supplied smilies pack (`data/images/smilies/`, alt text is the code: `:D`, `:shock:`, `xd`, `¬_¬`, ...) segment like emoji in both display and inputs — longest match at word boundaries only, so `a:)b` and `boxd` stay text. `SmilieData.CodeToFile` is the map; a smilie code is exempt from gemoji shortcode conversion or `:cat:` would become the unicode cat. GIFs decode with the hand-written `GifDecoder` (disposal handling, delay 0 = 100ms) into an `IAnimatedImage`; the two draw sites (`Text` inline images, `Image`) resolve `FrameAt(TickCount64)` per frame. Box size keeps the image aspect (height 1.25em)|
|Premultiplied alpha|the 2D batch blends premultiplied (`AlphaBlend` = ONE, ONE_MINUS_SRC_ALPHA) but stb/GIF decode to straight alpha, so a transparent pixel's RGB adds straight into the framebuffer — twemoji's palette index 0 is green (71,112,76), which showed as a green box. `EmojiImages.Premultiply` runs on every emoji/smilie decode (zeroing RGB at alpha 0). `TextureLoader` has the same mismatch for any PNG whose transparent RGB is not black; fix there only with a visual check of its other callers|
|Long words in emoji lines|word tokens `flexShrink: 1` with a character-break style overlay, so a token wider than the pane shrinks and wraps inside itself instead of overflowing the row (the harness fixtures carry 68- and 200-char tokens to prove it)|
|`EmojiSegmenterTests`/`EmojiShortcodeTests`/`GifDecoderTests` pin segmentation, asset naming, conversion and GIF compositing/animation timing; harness views `lobby-room` and `race-chat` show it (emoji arrive a few frames in, so capture late steps; `race-chat` types an emoji into its input)||

## Fine-Grained Reactive UI (Sx)

SolidJS-style: signals, per-slot effects, **no vnode and no diffing**. Backed by `SignalsDotnet`.

- **Where**: `NFMWorld.UI/Sx/` — `Sx.cs` (component API), `Renderer.cs` (mount), `RenderScope.cs` (ownership),
  `Interaction.cs` (control states, `Pressable`), `SxContext.cs` (values for a subtree), `UiScheduler.cs` (frame
  batching).
- **Shared game components**: `nfm-world/UI/Components/` owns styled controls; keep document/controller behavior in
  the caller. `MenuButton` supplies menu colours and keyboard focus; `MenuTab` supplies tabs. Garage
  tabs use `keyboardNavigation: false` because their controller owns navigation, with `highlighted` for its cursor.
  `EditorControls` and `EditorPalette` share editor buttons, document tabs, fields, sections and lazy modal shells.
  Pass live accessors (`Sx.TextInput` also accepts `textStyle`) and construct dialog content in its factory;
  never reuse nodes from a disposed branch.
- **`Sx.View(style: () => Sx.Styles(...), children)`** — `style` and `text` parameters are `Func<>` accessors, and a
  child that is a `Func` is a **reactive slot** installed as its own effect. A component method runs **once**.
- **Flow**: `Sx.Show(when, then, otherwise)` (one branch exists), `Sx.For(each, row)` (keyed by value identity, no
  `key` prop), `Sx.Switch(signal, branches, fallback)`. There is **no `Index`** — `For` is the only list helper. All of
  them mount their content under a fresh `RenderScope` and use a **flow host** (`Display.Contents`, dropped from the
  layout pass) as their anchor.
- **Themes**: the shared controls (`Button`, `MenuButton`, `MenuTab`, `Controls`, `MessageDialog`) take their look from
  `UiTheme.Current` (`nfm-world/UI/UiTheme.cs`). `UiTheme.Provide(theme, () => ...)` gives a subtree another theme;
  build the nodes inside the callback. `BasePhase.UiTheme` picks a phase's theme, dialogs and notices included:
  `UiThemes.World` unless overridden, and the stage, model and campaign editors return `UiThemes.Editor`, whose colours
  are its own so that menu changes cannot reach them. A new look for shared controls is a new `UiTheme`, not literals
  in the control. `SxContext<T>` is the mechanism, for any other value a subtree should share.
- **Menu look** (`UiThemes.World.cs`, `SignPalette`, `Signs`, `Components/SignUi.cs`): navy signboards with an ink outline
  and one cut corner, light blue for what is selected (with ink text), checkered fills, and Adventure lettering for titles,
  labels and buttons. Body text and names stay in NotoSans. Build screens from `SignUi`: `Row` (menu rows from the left
  screen edge), `Title`, `Heading`, `Panel`/`PanelStyle`/`Header`, `RowBoard` (list rows), `Meter`, `Places`. Adventure has
  no arrows or tick marks; the fallback glyphs look oversized beside it.
- **Control states**: `Sx.Pressable(onPress, state => styles, state => children)` handles hover, focus, pressed,
  selected, disabled, Enter/Space and press routing. Don't wire `hovered`/`focused` signals by hand; a control that
  cannot be a `Pressable` uses an `Interaction` with `Track` and `SetFocused`. `StateStyles<T>` holds a style per state.
- **Style properties**: add a field to `Styles`, `TextStyles` or `TextInputStyles` and the generator does the rest;
  `[StyleDefault]` sets its `Resolved` value. Shorthands: `padding`, `margin`, `border` and `inset` take `8`,
  `(vertical, horizontal)` or `(top, right, bottom, left)`, plus `gap` and `borderRadius`. A single property wins over
  its shorthand. `null` means "leave it alone"; to remove something from the style below, use
  `overlay.Unset(Styles.Property.BackgroundTopColor)`.
- **Custom drawing**: override `Component.Paint(in Canvas canvas)`. It works in style units from the content box's
  corner, and `canvas.Text` takes a baseline and a `TextStyles`. `RenderContent` is the raw pixel version.
- **Diagnostics** (`UiDiagnostics`, logged once as `[UI]`): an accessor that throws, and in DEBUG a press that lands on a
  handler under a `pointerEvents: false` ancestor, or a control in a tree that another component only paints
  (`HudScaleHost` content gets no input).
- **Styles**: `Sx.Styles(...)` builds a `Styles`; every field is nullable and `Styles.Over` leaves unset fields alone.
- **Scheduler**: `UiScheduler.Instance` (installed on first `UiRenderer` construction) replaces
  `Effect.DefaultScheduler`, so every write made during a frame coalesces into **one effect pass** at end of frame.
  Nothing in the UI fires timers itself.
- **SignalsDotnet is vendored** — `SignalsDotnet/` (submodule, `uwx/SignalsDotnet` branch `nfmw`) rather than the
  NuGet package. Upstream 3.4.1's `SignalsRequestedObservable.SubscribeCore` discarded the disposable returned by
  `subject.Subscribe(...)`, so `SignalsRequestedDisposable` only ever cleared the ambient scope and every compute
  that reused a scope left an observer on its subject **forever**. After ~30 minutes of HUD updates one subject held
  over a million observers: `Signal.Value` fanned out to all of them and the game fell to 2 fps with the cost
  aggregating over time (not a per-frame cost that was always there). Rebase the one-commit fix on any upstream bump
  and re-check that `_currentScope`'s subscription is still disposed with the compute.

### Sx gotchas

| Gotcha | Rule |
|---|---|
| Reactive slots | A `Func<T>` prop or `Func<object?>` child is an effect. Pass `() => value`, never a snapshot — a plain value is read once at mount and never updates. |
| Components run once | There is no re-render. Anything that must change feedbacks through a signal read inside a slot. |
| Flow hosts | `Show`/`For`/`Switch`/slots insert into a `Display.Contents` host, which Yoga flattens out of layout. Don't give a flow host padding/background and expect it to apply. |
| `For` keys by value | Rows are keyed by item equality and built **once**; moving them only reorders nodes. So a row remounts whenever `each` yields a new item value (a freshly built record or string does), and the `index` passed to the row is the one it was created with — read position from a signal inside the row, not from that argument. |
| Scopes own effects | Content mounted by a flow helper lives in its own `RenderScope`, adopted by the flow owner so root teardown releases it too. Disposed child scopes detach from their owner. Reusing a node across mounts without adopting a new scope leaves its effects dead. |
| A bind's first run is untracked | `RenderScope.Bind` computes the initial value inside `Signal.UntrackedScope()` and only then installs the effect, and `Show`/`For`/`Switch` mount their first branch the same way. Running it eagerly under the caller's computation subscribed that enclosing effect to every signal the child read, so one child's hover re-ran the parent slot and rebuilt its whole subtree — which is what made the create dialog reload its gamemode plugin on hover. |
| Style structs are nullable | `Styles` fields are `T?` on purpose (merge semantics). Setting a field to its CLR default is not the same as leaving it null. |
| Rows in a scroll container | Yoga's web default `flexShrink: 1` squeezes list rows to their padding, so a long list shows crushed rows (or one solid block) instead of scrolling. List rows need `flexShrink: 0` — the main-menu items and `LobbyView.Row` set it. |
| Scroll needs a bounded viewport | A `flexGrow: 1` scroll container inside a dialog with no height bound never scrolls: the auto-height panel grows to fit its content, so the list's viewport is the whole list. Give the dialog `maxHeight` + `minHeight: 0` and let it scroll itself (`Overflow.Scroll`) for windows too short for the form, and keep the list's own `minHeight` small enough that the two do not fight. The lobby create dialog's stage list failed exactly this way |
| Scroll is both axes | `Overflow.Scroll` has no X/Y split in `Styles`, so any direct child wider than the viewport adds a horizontal scrollbar. Put rows and messages in a `width: 100%`, `flexShrink: 0` column inside the scroller; long messages use `Sx.WrappingText` at 100% width. |
| Off-screen paint | `Component.PaintChildren` skips a child whose border box lies entirely outside the inherited clip, so a scrolled list only pays for its visible rows. Rows still lay out; only painting is skipped. Flow hosts (`Display.Contents`) are never culled by their own box — they have none. The test uses the same origin the paint will, so a `IgnoresScrollOffset` popup is not culled by the container's scroll offset. |
| Popups inside a scroll container | an absolutely positioned child of an `Overflow.Scroll` node is offset by the scroll at paint time and counts towards the scroll extent, so a context menu or dropdown anchored in a scrolling list slides away and adds its own height as scrollable space. Set `Component.IgnoresScrollOffset` on the popup: it then paints at the unscrolled origin and is dropped from `UpdateScrollExtent`. It is still clipped by the container. |
| Hidden nodes have no z | `Component.EscapeZ` ignores a node whose `IsDisplayed` is false, so a closed popup (`display: none`, z 1000) neither presents its own z nor hoists a descendant's. Counting them tied every open popup to the same z as the later of two closed ones, and the later-sibling tie-break handed the hover/press to the wrong column — the create dialog's gamemode dropdown lost every hit to the stage list's search field, whose closed `TextEditContextMenu` sits at z 1000. `ZIndexHitTestTests.HitTest_HiddenZIndexedChild_DoesNotHoistItsSibling` covers it |
| Scrollbars overlay content | `RenderScrollbars` draws inside the padding box's right/bottom 6px, over the content. A scroll container holding buttons or fields needs `paddingRight: 8` (and `paddingBottom` for the horizontal bar) or the bar sits on top of them — the stage editor's hierarchy, parts grid, inspector, property panels and dialogs all set it. |
| Mouse pixels vs styled lengths | `MouseEvent.Position` is in window pixels; `Styles` lengths are multiplied by `G.Scale` at layout. A node placed from a mouse position (menu overlay, rect-selection box, hierarchy context menu) must divide by `G.Scale`, or it lands at `position × scale` and can paint over neighbouring panels. |

### Yoga port

`Microsoft.UI.Reactor.Yoga` is a hand port of [microsoft-ui-reactor's C# Yoga](https://github.com/microsoft/microsoft-ui-reactor/tree/main/src/Reactor/Yoga),
and it lags upstream. Layout bugs that read as "impossible" numbers (a row hundreds of millions of
pixels tall, text laid out at `y = -3` inside its own row) are usually a missing upstream fix — diff
the affected function against upstream before debugging the tree. Two that were ported:

| Missing fix | Symptom |
|---|---|
| facebook/yoga#2038 (`DistributeFreeSpaceSecondPass`) | Dividing by a **small positive** shrink-total residual instead of skipping it gave `~1e8`-pixel child sizes; a scroll container's rows all landed off-screen and the list painted as one flat block. Ours tested `== 0`; upstream tests `>= 0`. `YogaScrollFlexTests` covers it. |
| facebook/yoga#2042 (`CalculateLayoutInternal`) | A cached measurement was reused across different owner sizes, so a subtree with percentage sizes got another parent's result. `CachedMeasurement` now records `OwnerWidth`/`OwnerHeight` and `YogaStyle.ResolvesAgainstOwnerWidth/Height` gates the hit. |

---

## Gamepad & touch input

- **One binding per device** — every keyboard binding in `SettingsMenu.KeyBindings` has a paired
  `Pad*` property (`GamepadInput`, DriverInterface), persisted as `pad_*` config lines beside the
  `key_*` ones. An action fires from either device; rebinding one never clears the other. Pad
  capture in SettingsView clears any other action bound to the same pad input.
- **Delivery is virtual keys** — `WorldGame.UpdateInput` polls the pad (`SdlWindow.GetGamepadState`,
  first connected standard gamepad, refreshed in `PumpEvents`) and the web touch set
  (`GameSparker.TouchPressedKeys`), resolves each pressed input to its action's keyboard key (or a
  pad-virtual key `KeyBindings.PadVirtualKey` when the action has no keyboard binding), and
  dispatches ordinary `KeyPressed`/`KeyReleased` edges through `GameSparker`. Held state merges
  into the `Keys` snapshot passed to `KeyHeld`; pad-virtual keys never enter that bitfield and are
  matched at binding-check sites via `KeyBindings.KeyMatches`. `RaceInputController` additionally
  polls the pad state directly (`Refresh`/`RefreshCamera` pad parameter) for held driving inputs
  whose keyboard binding is `None`. A fixed menu mapping (d-pad to arrows, A/South to Enter,
  B/East to Escape) layers on top of the bindings so menus are pad-navigable with any binding set,
  but it is menu-only: suppressed in an unpaused race (South/East are Handbrake/AerialStrafe
  there, and Enter/Escape would pause), and where it fires it replaces that input's bound
  delivery for the frame instead of adding to it (South is Enter xor Space, never both).
  D-pad presses are flagged (`GameSparker.PadNavigationDispatch`, set by `WorldGame` around the
  dispatch) so `GameSparker` can fall back to `KeyboardNavigation` focus movement — but only on
  phases that don't handle keys themselves (the lobby) plus the free-play rules panel, whose
  phase ignores arrows. On key-handling phases (main menu, garage, race, stage select) the
  fallback must not run: it steals focus (in the garage, onto the category strip, after which
  Right changes category instead of car). Enter activates through the fallback only where the
  phase didn't already (no-override phases; in the panel, when focus is not on RACE).
- **Defaults** — RT accelerate, LT brake, left-stick steering, A handbrake, X/Y aerial bounce/look
  back, LB/RB look left/right, Start enter, View toggle HUD, L3/R3 car cam/cycle view.
- **Settings glyphs** — the pad button in each binding row shows the bound input's Xelu prompt
  (`data/images/prompts/xbox/`, CC0 — see `CREDITS.txt` there) beside its short name.
- **Web touch controls** — coarse-pointer browsers (or `?touch=1`; `?touch=0` hides) get an HTML
  overlay (`NFMWorld.Browser/wwwroot/index.html`/`main.js`) whose buttons name actions
  (`data-action="Accelerate"` etc.) and hold them via `Program.SetTouchAction`, multi-touch safe.
  The prompt PNGs it loads (`wwwroot/touch/`) are copied at publish from
  `data/images/prompts/touch/` — one source copy. The preview head has no overlay.

## Discord Rich Presence

Desktop only (`nfm-world/Mad/Discord/`, `WorldGame.DiscordPresence.cs`), on by default, Settings → Game. A phase
overrides `BasePhase.Presence`; a new phase without one shows nothing. `ActivityKey` keeps the timer running while the
details change. `DiscordPresenceService` sends the latest presence at most every 4 s, because Discord drops faster ones.

- The application id comes from the archive (`/auth/discord/client-id`, the sign-in application) or `NFMW_DISCORD_CLIENT_ID`.
- Pictures are URLs Discord fetches. Archive stages use `/assets/{hash}/thumbnail.webp`, which serves listed stages only.
  `DiscordThumbnails` checks a URL before using it: never send an unverified one, since the hash of an unlisted stage
  is what grants access to it.
- **Invites** — a member of an open lobby game advertises a party and a join secret (`LobbyPhase.WithInvite`), which
  enables Discord's Invite and Ask to Join. `DiscordInvites` keeps an accepted one through start-up and sign-in until
  the lobby has its game list. Never connect to the host in a secret: the client presents its session token there. An
  activity with a secret cannot have buttons. `DiscordLaunch` registers the `discord-<app id>` link that starts the game.
- Shipped stages use `NFMWorld.Archive/wwwroot/stock-thumbnails/<stage id>.webp`, which are checked in. A new shipped
  stage needs one (480x270); without it the logo is shown.

## Campaigns

`data/campaigns/{id}.txt` are the bundled ones (`CampaignDefinition.Load`); the player's are
`data/campaigns/user/*.txt` and Archive ones are `RadpackCampaign` packages holding the same text. A file with `id(guid)`
is custom: it may be an incomplete draft, its progress is keyed `custom:<guid>` and it earns no rewards.
`CampaignValidator` decides what is playable; `References` lists what is not shipped, and a published campaign may only
reference downloadable `archive/<sha256>` assets, which may be unlisted (checked by the Archive against the validator's
output). `ContentPicker` accepts a pasted ID, because unlisted assets are in no search.

- `CampaignDefinition.Serialize` is the only writer. A new directive needs the parser, the writer and the editor.
- `name`, `description` and `stagename` take the raw text between the outer parentheses; ids cannot contain commas.
- UI: `CampaignPhase` (play; `testDrive` unlocks everything and saves nothing), `CommunityCampaignsPhase`,
  `CampaignEditorPhase` (`Mad/UI/CampaignEditor/`, harness views `campaign-editor` and `community`).
- AI and gamemode plugins are published on the website only; `PluginPackage` wraps a `.dll`. An `archive/<hash>`
  plugin id is its own package path. Multiplayer does not accept community gamemodes.

## Gamemodes (plugins only)

- **Destructible stage pieces** — `BackendStage.Destruction.cs` keeps damage by original piece index;
  only `set` pieces whose model explicitly declares positive `maxmag` opt in (`CarStats.HasMaxmag`,
  preserved by radpack serialization). `CarPhysics` reports the strongest contact per piece and car
  with a short cooldown. Online owners send reliable `C2S_StageImpact`; the GM checks ownership,
  proximity and bounds, accumulates damage on its tick thread and broadcasts `S2C_StagePieceState`.
  Attach/reconnect snapshots include partial damage and destroyed pieces without replaying debris.
  Broken pieces leave `Pieces` and their quadtree shapes are filtered out. Local restart restores them.
  `ClientStageRenderer.Destruction.cs` owns bounded, short-lived polygon debris (`StageDebris`) driven
  by the breaking car's velocity. Destructible models bypass coplanar surface removal so breaking one
  cannot expose a hole in its neighbours. Older radpacks need repacking to record the explicit opt-in.
  Surviving hits carry cumulative deformation in `StagePieceState`; `StageObjectDamage` rebuilds
  deterministic dents from pristine polygons, preserving their colours. Each damaged visual owns its mesh.
  Live surviving hits play spatial `lowcrash1-3`; breaks play `obj1-4`. Snapshots restore geometry
  silently, and local restart clears dents and owned audio/meshes.

Gamemodes are compiled `.NET` plugins — the Lua path is gone. Singleplayer and multiplayer share one code path.

**Deathmatch** (`NFMWorld.Gamemode.Deathmatch`, `nfmm/deathmatch`) is the timed free-for-all: configurable
minutes/respawn delay, cars respawn on a random clear grid slot after the delay (falling back to the slot farthest
from live cars when every slot is occupied), and the highest frag count wins at time-up. It does not need a new kill-credit channel: the owning client reports each alive→wasted transition
with `CarPhysics.LastDamageFrom` (the existing `PlayerState.DamageSource` credit), and the server credits that
roster slot. Deaths never end the match. `CheckpointsEnabled` is false for Deathmatch and wasting-only PvP, so
the host suppresses checkpoint glow, sounds, the checkpoint arrow/radar target and lap HUD. Deathmatch exposes
`HudState.Frags`, `HudState.MatchTimeMs` and per-slot `RacerFrags`; Classic HUD draws FRAGS beside WASTED, a
minutes:seconds match clock, and each opponent's frag count in the sidebar. Position is ordered by frags.
Gamemodes with respawns set `HudState.RespawnSeconds` for the local player while dead; Classic HUD draws
"Respawning in... N" in Adventure text near the centre. PvP sets it only when its respawn rule is active;
Deathmatch uses its configured delay.

### Match gamemodes

Knockout, Bomb, Stunts, Gauntlet, Escort, Sumo, TeamSumo, Zombie, Random, Juggernaut, Undead Uprising and Car Game are thin plugins over
`NFMWorld.Library/Gamemodes/Match/`. Start a new mode there unless it needs its own physics.

- `MatchServerGamemode` holds every rule. A plugin overrides hooks (`OnPrepare`, `OnTick`, `OnWasted`, `OnContact`,
  `OnStunt`, `OnCheckpoint`, `OnFinished`, `OnLeft`, `OnTimeUp`) and calls helpers (`Assign`, `SetModifiers`, `Eliminate`,
  `SetFocus`, `SetFuse`, `ShrinkArena`, `Notice`, `EndMatch`). It ticks at 63 tps locally and 20 on the game master: use
  `TicksInSecond`.
- `MatchState` is always sent whole, on change and every second, so a late join or reconnect needs nothing more.
  `MatchGamemode` applies it on the client, reports what its own cars did and builds the HUD readouts. `Racing` and
  `Races` have to match on both sides.
- **Cars** — `Assign` puts a player in another car mid-race (`BackendCar.TakeOver` keeps place, speed and share of
  damage). `CarModifiers` changes health, strength, knockback, invulnerability and power, and every client has to apply the
  same ones. `PluginServerGamemode.ReportPlayerCar` tells the game master, whose damage limits and collision checks need
  it. Race replays record the swaps. A swap in the air keeps the stunt state, because air control only starts on a
  handbrake press; `NavigationDriver` drops the old car's plan once the new one is on the ground.
- **Car roles** — a mode never refuses a pick. It hands a car out of a pool when the player's own does not fit
  (`GamemodeCars.Pick`): `any`, a built-in restriction id such as `nfmm-a`, or a list of shipped cars.
  `[assembly: GamemodeCarRole]` tells the menus (`GamemodeAbout`), read from metadata like `GamemodeInfo`.
- **Archive cars in roles** — a role's cars are also its examples: an archive car suits it when its top speed,
  acceleration, toughness and `Moment` are within `GamemodeCars.Alike` of one of them. With a car list as the game's
  restriction, `MatchServerGamemode.PickCar` takes the list's cars that are most like the examples, each side measured
  against its own field. `CarPoolRule.Draw` picks up to 16 list cars at the start (the lobby's `car_pool` parameter, never
  a client's) so everyone, including the game master, downloads them first. `GamemodeInfo.HandsOutCars` turns this on.
  The lobby's car picker hides cars that suit none of the gamemode's roles (`RoleCarFilter`), unless a role takes any
  car. It has to download saved and list cars to compare them. The server refuses none of this; a car that does not
  suit is swapped at the start. A mode with several roles also gets a "Suits <role>" category for each role that only
  takes certain cars. Harness: `car-picker.json` (`"gamemode"` picks the mode). `Gamemode(PicksCars = true)` (Random
  Races) removes the choice: no CHANGE CAR in the lobby, no car step in free play, and any car may ready up.
- **Team colours** — `ClientSidePlayerInfo.Dressed` paints a car in its team or role colour and drops finishes, skin and
  outline gradient. `BaseClientGamemode` does this for every mode with teams.
- **Teams in the HUD** — `BaseClientGamemode.TeamFor` gives a player's `HudTeam` (name, colour, word for one member). It
  defaults to the lobby team; modes with their own sides (Zombie, Gauntlet, Juggernaut) override it. Name tags, radars and
  the standings of every skin show it, so a new skin has to draw `HudRacer.Team`. `OwnReadout` and `CountReadout` are the
  coloured readouts.
- **Arenas** — `Gamemode(Arena = "arenas/…")` locks a mode to a shipped stage. The lobby server enforces it and stage
  pickers do not list `data/stages/arenas`. Sumo's tiles are pieces with `maxmag(2147483647)`, which cars cannot break;
  `BackendStage.CollapseArena(radius)` breaks those further out. `WarnArena(radius)` marks them (`AboutToCollapse`) and
  they blink red; Sumo does so five seconds ahead.
- **Bots** — `BotObjectiveFor` (race, attack, stunt, flee) and `BotMayAttack` steer the Classic AI. `Default` leaves it
  as it was. With an objective it also brakes before driving into the sea (`ClassicAi.Edges.cs`). That check
  asks `IsWaterAt`; `HasGroundAt` is also false at walls, and bots that braked for walls wedged there. `Flee` (Zombie's
  survivors, the Juggernaut) drives the course, since that keeps speed and power up, dodges a car that will pass within
  `DodgeWidth` in the next `DodgeTicks`, and rams at speed when `MayAttack` allows it (`ClassicAi.Flee.cs`). `IsHuntedBy`
  is `BotMayAttack` the other way round. Leaving the course for open ground or a power ramp was measured worse than
  staying on it. In Zombie only zombies hunt: `BotMayAttack` requires a zombie attacker and a survivor target.
- **Car Game** — `CarGameRules` holds the ladder of cars, strongest first; a racer's `Score` is their place on it. The
  `cars` option spreads that many over it, always from M A S H E E N to Formula 7. It ignores car restrictions.
- **Undead Uprising** — `BackendCar.Undead` marks a dead car still driving: `CarVisual` burns it, `MadSfx.MuteEngine`
  silences its engine, radar markers skip it and `LockTargetHelper` never targets it. `MatchGamemode.IsUndead(slot)` sets
  it from the racer's role; the server revives wasted cars as undead with `Assign(..., repaired: true)`. It is a race:
  the first living car to finish wins, or the last one left, and the undead are eliminated first. Undead laps do not
  count (`Races`). Living bots race and dodge (`Flee`), undead ones hunt.
- **Head start** — `MatchServerGamemode.Hold(racers, seconds)` holds cars in place (`MatchRacerState.HeldSeconds`,
  `CarPhysics.Halted`) and calls `OnReleased`; clients show it with `HeadStartReadout()`. The `headstart` option (default
  5 s) of Zombie holds the first zombie, Escort's the escorts, and Pass the Bomb's whoever is handed a new bomb, whose
  fuse is lit at the release.
- **Grid order** — `MatchGamemode.StartsInFront(slot)` gives players the places furthest ahead on the stage's grid.
  The stock grid's front is its highest index, and Escort puts the escorted cars there.
- `MatchGamemodeTests` plays the rules by reporting events; `MatchGamemodeRunTests` drives real cars and bots through both
  sides in the sandbox. Harness: `local-race.json` (`"gamemode"` picks the mode, `"options"` its rules) and
  `gamemode-about.json`.

### Gamemode facilities in the host

- **Every gamemode has a server side.** Completion is tracked server-side, so `GamemodeFactory` always
  constructs one; a client-only plugin cannot run. `NFMWorld.Gamemodes.StandardRace` is the shared
  completion kit: `TickCountdown` (works at both the client's and the GM's tick rates), `IsPlausibleCheckpoint`
  (+1 checkpoint exactly, corroborated against the relayed position), `BuildStandings` (winner, then running
  cars by position, then DNFs newest-death first) and `RaceProgress.TrackWasted`. PvP's server gamemode and the
  Rocket one both sit on these; keep new gamemodes on them rather than re-deriving the rules.
- **Minimum players and teams** — `[assembly: Gamemode(MinPlayers = …, Teams = …)]`, read by `GamemodeInfo.Read`
  from assembly metadata without loading the plugin, so the lobby server can do it for an untrusted upload.
  `MinPlayers` counts people, not bots; above one the mode is refused in singleplayer
  (`GamemodeCatalog.SingleplayerRefusal`) and the lobby will not start short of it. With `Teams` (2–4) the lobby
  puts each new slot on the smallest team (`SessionManager.SlotTeams`), players change theirs with `C2S_SetTeam` and
  the host moves bots; the gamemode reads `Team` (1-based) on both player infos. `LocalRaceHost` deals the
  singleplayer roster round. A shipped mode that declares either must also be told to `GamemodeCatalog.StockInfo`,
  because the lobby has no plugin files; `GamemodeTeamsTests` fails otherwise.
- **Archive gamemodes** — an `archive/<sha256>` id works in free play, campaigns and the lobby (`ContentPicker`).
  The lobby downloads it to read its attributes, and the race preparation sends it to every member and the game
  master, where it runs in the race worker. The lobby reports no result to the archive for one, since a community
  mode decides its own winner: no rating, drops or achievements.
- **Generic car inputs** — `Control.GamemodeActions` holds ten held booleans (`GamemodeAction(0..9)` /
  `SetGamemodeAction`), written each tick by `RaceInputController` from the "Gamemode Action 1..10" bindings
  and relayed through `CarFrame.TheBitFlags` bits 17–26 (indexed `TheBitFlags[i]`), so remote cars press what
  their owner pressed. `Control.Encode`/`Decode` still carry only the five vanilla inputs; gamemode actions do
  not ride them.
- **Generic physics facilities** (`CarPhysics`) — `Grounded` (contact as resolved at the end of the last step),
  `AddImpulse(x,y,z)` (world-space, Y positive downward), `AddLocalImpulse(forward,right,up)` (car frame; model +Z
  nose, +Y down, +X right, rotated by the same `UMath.Rot` sequence `Drive` uses for the wheels), `AddForwardThrust`
  (along the nose, pitch included), `ForwardSpeed` (velocity projected onto the nose, signed), `TurnYaw` (air
  heading, positive right). A gamemode arms impulses from its tick and they are consumed by that same step;
  `PreStep`/`PostStep` are host-only, since a plugin's handler there would outlive its own teardown. Entering the
  stunt/air-control path is the gamemode's job: set
  `Mtouch = false; StuntState = 1` (there is no `BeginStunt`; `Drive` zeroes the state while `Mtouch` is set). No
  jump/boost semantics live in the engine; `NFMWorld.Gamemode.Rocket` is the reference (double jump, directional
  airborne jump, Q/E heading control, boost as a top speed, per-car state in an `UnlimitedArray` indexed by
  `ClientSidePlayer.Index`).
- **HUD widgets** — a gamemode overrides `GetHudWidgets()` (client) with data records
  (`GamemodeHudWidget(Anchor, Label, Func<float>)`; anchors in `GamemodeHudAnchor`). The widget is data and the
  host builds the node (`GamemodeHudWidgets`), which is what keeps a sandboxed plugin's custom UI inside Sx.
  Every skin passes through `HudSkinRegistry.BuildWithGamemodeWidgets`, so declared widgets reach classic,
  world and JSON skins. Widgets are re-read against `PresentationRevision`, so a declaration after mount still shows.
- **Standard-completion UI is opt-in** — `BaseClientGamemode.UsesStandardRaceCompletion` (true for PvP, Time Trial,
  Rocket) replaces the old hardcoded gamemode-id checks in the race phase; an unscored mode returns false and gets
  no finish banner or death screen.

### Car coordinate conventions

Read this before touching anything that pushes, steers or orients a car. Every rule here was
established by measurement, not by reading the trig — the formulas read plausibly either way,
and getting one wrong ships a control that works backwards. **Assert against
`CarPhysics.NoseDirection` in a test rather than reasoning about signs**; the existing
coverage is `CarPhysicsArcadeHookTests` and `RocketArcadeBehaviourTests`.

|Rule|Consequence|
|---|---|
|**Y is positive downward**|"Up" is a negative Y impulse; a rising car's position value *decreases*. `World.Ground` is a floor constant.|
|**At yaw 0 the nose points +Z**|Throttle drives towards +Z.|
|**Screen-right is +X at yaw 0**|`FollowCamera` sits behind the car looking +Z, so its right is world +X. Check every left/right question against this.|
|**Yaw (`Rotation.Xz`) increases counter-clockwise**|Adding to yaw swings the nose from +Z towards **-X**, which reads as turning **left**. `control.Right` decreases `WheelXz`/`Xz`, confirming it.|
|**Model space is +Z nose, +Y down, +X car-right**|Only `up` gets negated when mapping to world. Negating `right` too inverts every sideways kick.|

- **Derive axes with `ToWorldAxis`, never hand-written trig.** It applies the exact `UMath.Rot`
  sequence `Drive` uses for the wheel contact points (xy by `Pxy`, yz by `Pzy`, then xz by yaw).
  A trig formula written from scratch disagrees with the rendered car at pitch/roll extremes and
  on flips — that is what produced three inverted-control bugs in a row.
- **`TurnYaw(degrees)` is screen-relative**: positive turns the player's right, and it negates
  internally because yaw increases the other way. Never add to `Xz` directly.
- **`NoseDirection` is not `Mxz`.** `Mxz` comes from wheel velocity, so after a spin or flip it
  describes where the car *slides*, not where it *faces*. Boost, steering assists and the
  `ForwardSpeed` cap all use `NoseDirection`.
- **A jump starts a stunt only if the gamemode says so**: `Drive` zeroes `StuntState` on every
  `Mtouch` tick, so set **both** `Mtouch = false` and `StuntState = 1`. There is no engine helper.
  `StuntState` is 0 grounded, 1 take-off (promoted to 2 next tick), 2 airborne, -1 wall-riding.

### Architecture

- **One race phase** — `nfm-world/Mad/Gameplay/RacePhase.cs`. It composes `RaceInputController` and
  `RaceCameraDirector` and talks to an `IRaceHost` (`NFMWorld.Library/Gamemodes/RaceHost/`):
  - `LocalRaceHost` — singleplayer: runs the factory's `IServerGamemode` in-process, so SP exercises the same
    client/server split as online play.
  - `NetworkRaceHost` (`nfm-world/Mad/Gameplay/RaceHost/`) — multiplayer: bridges an `IMultiplayerClientTransport`
    (join token, C2S/S2C packets) to the same interface.
- **Contracts** — `IGamemode` and `IServerGamemode` in `NFMWorld.Library/Gamemodes/`. Base classes:
  `BaseClientGamemode` / `BaseServerGamemode`.
- **Players are the source of truth** — gamemodes own `ObservableUnlimitedArray<ClientSidePlayer>` (`Players`, each
  with a `BackendCar? Car`). `ClientStage.SetPlayers(...)` observes the collection and each player's `CarChanged` and
  keeps one `CarVisual` per car. Race phases do not keep a `CarsInRace` array; `BaseStageRenderingPhase` phases
  (garage, menu) still use `ClientStage.SetCars`.

### Car selection and Time Trial

- The main-menu background car and the quick-select preview sit on `GetStartTransform(0, 1)`: a custom
  first spawn when the stage has one, otherwise the stock grid's first slot. Both subtract `GroundAt`
  and copy the spawn rotation, so a stage's start height and roll are honoured. The showcase camera adds
  the car's yaw to its orbit angle, so a rotated spawn is still framed from a front three-quarter view.
- **Free play is the local rules surface.** FREE PLAY opens the stage selector, then a rules panel
  built from `GamemodeCatalog.ConfigFields` (PvP, Deathmatch, Rocket). RACE carries the stage,
  gamemode and config into the quick car picker and `LocalRaceHost`, so multiplayer gamemodes can be
  exercised in singleplayer; Rocket Madness is one of those entries, not a separate menu row.
- Main-menu GARAGE commits with SELECT CAR/Enter; Back cancels. `MenuHistory.Car` is the shared car for
  free play, time trials and lobby identity, persisted through VFS in `data/cfg/menu-history.json`.
  Entering a race remembers only its stage; test drives and dev commands must not overwrite the garage choice.
  The ONLINE list shows each public car's publisher (`CarStatsViewModel.Author`, from the archive
  search result) instead of the collection name; it is remembered while that car is previewed.
- The garage is four pages (`UiState.Garage.Page`): home menu (`CHANGE CAR` / `CUSTOMIZE CAR` / `INVENTORY`
  / `SHOP` / `BACK`), the car browser, the customizer and the inventory. The UI is two floating panels over the live stage, not a
  full-height column: the menu is anchored at `PanelInset` and sizes to the home rows (height-capped only on the list
  pages, which is what lets those lists scroll), and the stats card is anchored to the **opposite** edge so the car is
  framed in the gap between them. The browser is a two-column card grid (`CardWidth` is (menu content − gap) / 2; keep
  them in step with `MenuWidth` or the list gains a horizontal scrollbar) whose tabs are
  `UiState.Garage.Categories` — every installed collection with a drivable car, then `Online`. Local and archive share
  one picker: the archive tab is just the last tab, and its cards appear as the search returns. Each card shows a
  baked image of the model (`CarThumbnails`, one or two renders a frame into an offscreen target from a front-right
  three-quarter view); the paint invalidates that car's image. `CarThumbnails.RenderPending` must be called from the
  garage phase's `Render` (both `GaragePhase` and the inline garage in `MainMenuPhase`).
- **Broken models are not cars.** `BackendCar`'s constructor builds a four-wheel contact set from `Wheels[0..3]`, so an
  unfinished model-editor export with fewer wheels throws. `BackendCar.IsDrivable` gates the picker list, the category
  tabs and `SetupCurrentCar`, and `MainMenuPhase.SetupMenuCar` falls back when the remembered car is not drivable.
- The car is the focus: `MenuCameraDirector` fits the garage distance to `BackendCar.MaxRadius`
  (`clamp(3.2 × radius, 420, 2400)`) and offsets it by `GarageFraming` — a fraction of the viewport half-width, so the
  car keeps the same screen position whatever its size. `GarageCameraControls` asks `GarageView.OverUi(x, y)`, which
  tests the panels' **measured rectangles**; don't reintroduce a hardcoded column width there. Keys are routed in
  `GarageController` (a tree root handler only runs while the root is focused): arrows walk the grid (up/down by
  `GridColumns`), Enter commits, Esc backs out or clears the search. Held arrows arrive as repeats, which
  `BasePhase.KeyRepeated` forwards; a focused text field owns the keys, anything else does not.
- Paint: cars declare up to four colours (`1stColor(..)`…`4thColor(..)`), the parser tags polys with `ColNum`, and
  `CarPaint` (`NFMWorld.Library/Util/`) rewrites the tagged polys on the shared `Rad3d`. `BackendGameSparker.GetCar`
  applies the saved overrides, which is what carries the chosen paint into races; the original colours are captured
  per instance before the first rewrite, so changing or resetting an override restores them. The preview's
  `CarVisual` copied its polys at construction, so a live paint change copies the colours into that mesh and rebuilds
  it. Overrides persist in `data/cfg/car-colors.json`.
- The lobby offers the shipped modes in `MultiplayerContentPolicy.Gamemodes` plus any archive gamemode; config controls follow the
  selected mode. **Time Trial is deliberately absent**: it is singleplayer-only and competes through archive leaders,
  not a hosted race. The `nfmm/timetrial` server gamemode exists only for the archive validator's simulation.
  Real remote racers in PvP remain roster players, not `IsFake` replay ghosts; they are drawn translucent and driven
  without inter-car collisions.
- **Time Trial hub** — `TimeTrialPhase` (`nfm-world/Mad/Gameplay/`) is one screen over the live stage preview:
  stage list/search on the left, car strip and the selected car's top-10 archive board in the middle, per-row ghost
  toggles and WATCH. It replaces the old stage-select → car-select flow; `MainMenuPhase.OnTTClicked` pushes it
  directly. A board is keyed by the stage and car gameplay keys (the hub computes them from the loaded stage and car), so a paint job or a music change keeps its board and only a physics change opens a new one.
  The hub downloads up to five selected recordings and passes them to the gamemode as `"ghosts"` (a
  `SavedTimeTrial[]`) plus `"ghostNames"` (a `string[]`). Passing the key at all means "only these"; without it the
  gamemode falls back to the local best run. The local best is *not* one of those replays: the hub passes
  `"localBest" = true` and the gamemode re-reads the best run every `SetupRun`, so pressing R after finishing shows
  the improved run instead of the copy the hub loaded when it opened. The player's own uploaded best is a
  leaderboard row beside "Your best" and names the same run, so the hub hides it from the selector
  (`TimeTrialIdentity.IsOwnBestUpload`: same account and tick count) while `WorldRecord` still carries the unfiltered
  top time, and the gamemode also dedupes by `SavedTimeTrial.Digest()` as a backstop. A local best from older
  physics (`Version != CURRENT_VERSION`) is not "Your best": the hub drops it from the board and the gamemode ignores
  it, and the gamemode's save-best check (`IsCurrentPhysics`) then lets the first current run replace that file even
  when it is slower — otherwise the obsolete file stayed the best forever and the player's fresh upload raced beside
  it. Up to nine ghosts can be
  selected.
  `SavedTimeTrial.TickCount`/`SplitCount`/`GetSplit`
  exist so a plugin can read a recording without reaching into `DemoData`.
- **A time-trial car starts on the stage grid.** `TimeTrialGamemode.SetupRun` places each car through
  `BackendStage.GetStartTransform(index, Players.Count)`, the same grid PvP uses, so a stage's `xstart`/`zstart`/
  `startheight` overrides apply and a solo car sits behind the line rather than at the world origin. Ghost cars copy
  the player's pose, because they are re-simulated from recorded controls and must start where the run did.
- **Time trials are ranked by gameplay key, not content hash.** `GameplayIdentity` (`NFMWorld.Library/Content/`)
  hashes what the simulation reads and nothing else: `Stage(StageLoader)` and `Model(Rad3d)` (cars and stage
  pieces). It writes the object **member by member through reflection, not as TightPack bytes**, and **only members
  marked `[AffectsGameplay]`** (`NFMWorld.Library/Mad/AffectsGameplayAttribute.cs`, on `Rad3d`, `CarStats`, wheels,
  boxes, collision meshes, `PiecePlacement`, `StageLoader`, `StagePhysics`, starts, walls). Members go in by name
  (TightPack numbering, ordering and formatters cannot move a key) and a member at its default (zero, false, null,
  empty) is left out. It adds `Rad3d.MaxRadius` because the polys size the collision bounds. Music, weather, fog,
  names, paint, wheel art, engine sound and the like are marked `[NoGameplayEffect]`, so they cannot move a key, and a
  type that gains an unmarked member keeps every key. A content hash covered the whole radpack, so every cosmetic or
  serializer change split the stock boards (the weather fields did exactly that to The Stretch). **A new serialized
  member needs exactly one of the two attributes; mark it `[AffectsGameplay]` if the simulation reads it, or two
  courses that differ in it share a board and a ghost desyncs.**
  `GameplayIdentityTests.EverySerializedMemberOfAWalkedType_SaysWhetherTheSimulationReadsIt` walks every type reachable
  through `[AffectsGameplay]` members and fails on a member with neither, and the writer throws for a type none of
  whose members is marked. A newly marked member that existing content already sets to a non-default value changes
  those keys, so bump `GameplayIdentity.Version` with it. `Keys_ArePinned` pins two keys.
  Archive side: `GameplayKeys` caches key per content hash, `TimeTrials.StageKey/CarKey` rank, `StageHash/CarHash`
  stay as history; rows whose key cannot be derived have NULL keys and are on no board.
- **Ghost HUD** — the gamemode fills `HudStateData.Ghosts` with `HudGhostStanding` (race position, recorded ticks,
  split delta at the player's latest checkpoint). `RacePhase` copies them to `UiState.RaceState.Ghosts`; `RaceGhosts`
  draws the list outside the HUD skin, so every skin gets it. Deltas are positive when the ghost is ahead.
- **Archive time-trial control** — `/leaderboards` is the public stage → car board browser; staff get a Moderate
  link to `/moderation/timetrials`, where a moderator can delete an individual replay and an administrator can clear
  the table (`DELETE` confirmation). Deleting a row removes its content-addressed replay file when no other row
  references it. The stage hero is the same plain card for shipped and uploaded stages (no rendered art): an uploaded
  stage's only extra is a **View asset** button to `/asset/{id}`, which is where its 3D preview lives.
- `IGamemodeContext.IsMultiplayer` distinguishes online sessions from local play. Never infer this from player count.
  Time Trial restart is local (`R`), because a time trial never runs through `NetworkRaceHost`.

### Plugin layout & lifecycle

- **Layout** — `data/gamemodes/{id}/gamemode.dll`, `data/ais/{id}/ai.dll`. The file name is identical in every
  plugin of a kind; the folder disambiguates.
- **Authoring** — derive from `PluginGamemode` / `PluginServerGamemode` (gamemodes) or `PluginAi` (AI), and mark the
  assembly with `[assembly: Gamemode(Name = ..., Description = ...)]` or `[assembly: Ai(...)]`, plus
  `GamemodeConfigProperty` / `GamemodeConfigPropertyOption`.
- **Config in the UI** — the lobby's create page renders whatever the gamemode declares: one dropdown per property
  with options, labelled from a `GamemodeConfigProperty` and its `GamemodeConfigPropertyOption`s. Nothing in the client
  hardcodes a gamemode's options. The schema is read **once, by `LobbyPhase.OnSetGamemode`**, through
  `GamemodeCatalog.ConfigFields(id)` (a `GamemodeConfigProperty` projection holding plain records), which loads the
  plugin, copies what it declares and releases it. It is then published as `UiState.Lobby.GamemodeFields`, and the view
  renders only that. A view slot must never read the plugin itself: a slot re-runs for reasons the schema does not
  depend on (a child's hover, a sibling's value), and each run would load and unload the whole assembly.
- **Bots in a session** — the creator's client simulates every bot it fielded, and only that client
  (`(player.Info.IsBot && player.Info.OwnerId == ClientPlayer.Info.Id)`). Bots reserve real lobby slots with fresh ids
  (`SessionBots.Place`, filled at creation within `MaxPlayers`, including the creator), get no join token,
  and are excluded from the GM's `PlayerCount` — a bot never sends `C2S_RaceLoaded`. Their state is relayed by their
  owner under the *bot's* id (`C2S_PlayerState.PlayerId`), and the GM accepts it only when
  `PlayerInfos[id].IsBot && OwnerId == sender`. A receiving client must not apply relayed state to a car it simulates.
  The host changes a bot's car in the match lobby (`C2S_SetBotCar`, checked by `SessionManager.SetBotCar`). The picker is
  the player's own with `ownCar: false`, which hides customization, shows stock colours and leaves the garage car alone.
- **Build** — `Plugin.props` is imported by each plugin project; `Plugin.Plugins.targets` is imported by each *host*
  (`NFMWorld`, `nfm-world`, `NFMWorld.Server.Game`, `NFMWorld.Library.Test`) and builds the plugins, passing its own
  output dir down so each plugin copies only its own output. `PluginOutputRoot` is the only property handed down: it
  is global, so anything else (an id, a folder) would also reach every project the plugin references and give each
  plugin its own build of the shared libraries. Restore is skipped when the plugin already has
  `obj/project.assets.json`, so a host rebuild costs a no-op Build per plugin.
  `PublishPlugins` publishes the plugin's whole destination folder, not just the assembly and its
  `.pdb`, so a plugin's own assets (Rocket's `sound/`) reach a release; a plain build always shipped
  them because the copy is the whole folder, which is why the gap only showed in shipped builds.
- **Resolution** — `GamemodeFactory.Create(id, config)` in `NFMWorld.Library/Mad/Multiplayer/GameModes.cs` loads the
  plugin fresh (no cache) and returns a `NativeGamemodeFactory`. There is **no fallback**: a missing plugin throws.
  `BaseGamemodeFactory.Config` lets a caller build a second factory for the same run.
- **Loader** — `NFMWorld.Library/Gamemodes/DotNet/GamemodePlugin.cs` reads the assembly into memory, loads it into its
  own **collectible** `AssemblyLoadContext` (`PluginLoadContext`), then reflects the gamemode types once.
- **Unloading** — `BaseGamemodeFactory.End()` (overridden by `NativeGamemodeFactory` to call `GamemodePlugin.Unload`)
  releases the context. `RacePhase.Dispose` does it for the client, `LocalRaceHost.Dispose` for the singleplayer
  server side, and `RaceOrchestrator.TickServerGamemodes` when a server-side race finishes.
- **Unload verification** — `PluginUnloadVerifier` (DEBUG) asserts the release actually took, since a silent failure
  is indistinguishable from success. `End()` arms it with a `WeakReference`; `WorldGame.Update` and
  `RaceOrchestrator.TickServerGamemodes` call `Verify()` **after** that frame's teardown, and it judges only plugins
  armed on an earlier frame.
- **One factory per run** — a factory owns what it loaded and releases it in `End()`. Never share one between two
  `RacePhase`s: the replaced phase's `Dispose` is deferred to end-of-frame, so it runs after the replacement is live
  and would unload the plugin out from under it. The `map` and `car` dev commands are the cases that matter; they
  build a fresh factory instead.
- **A running game keeps the plugin it loaded: edit → rebuild → relaunch.** The host copies the built plugin into
  `bin/.../data/gamemodes/{id}/gamemode.dll`, but an already-running process holds its in-memory copy, and
  `NFMWorld.Library.Test/bin` is built separately. So a test can pass against new source while the game still runs
  old source — which once cost a full round of false debugging on a `StuntState` predicate that was correct all
  along. When behaviour contradicts the source, compare the deployed DLL's timestamp with the `.cs`, or
  `strings <dll> | grep <new symbol>`, before touching the logic.
### Gotchas

| Gotcha | Rule |
|---|---|
| Assembly identity | Ship the file as `gamemode.dll` / `ai.dll` by **renaming at copy time** (`Plugin.props`), never via `TargetName`/`AssemblyName` — those rename the assembly *identity* too, and the runtime refuses to load two assemblies under one identity |
| Plugin dependencies | Reference shared assemblies (`NFMWorld.Library`, `TightPack`, …) with `Private="false" ExcludeAssets="runtime"` so the plugin resolves against the host's copies instead of shadowing them |
| `DisableTransitiveProjectReferences` | every plugin csproj sets it, so a type used from a transitive dependency needs its own explicit reference |
| Target resolution timing | read `$(TargetDir)` inside the target, not at evaluation time — the SDK sets it after the project body |
| Unload is silent | `AssemblyLoadContext.Unload()` on a context something still references does nothing and reports nothing. Any surviving reference — a gamemode instance, a `CarVisual`, a reflected `ConstructorInfo` — keeps the assembly loaded, so teardown drops them *in order*. `PluginUnloadVerifier` is what turns that silence into a signal: it throws in a DEBUG build and logs `Logging.Error` otherwise, so a leak in a shipped build is still visible |
| TightPack pins the context | a plugin's generated code registers its formatters into TightPack's **static** table from each type's static constructor, and they hold the plugin's types for the process lifetime. `TightPackFormatterRegistry.DropFormatters` (→ `TightPackFormatterProvider.UnregisterAssembly`) removes them in `Unload`; without it the plugin never unloads, with no error to show. Lookups are also memoised per closed type in a generic static field, which is safe: an instantiation over a collectible load context's types is allocated in that context's loader allocator and dies with it. A `Type`-keyed cache would pin, which is what `GamemodePluginUnloadTests.End_ReleasesTheAssembly_AfterItsTypesWereSerialized` guards |
| Teardown ordering | release the objects that reference the plugin *before* the factory's `End()`. `RacePhase.Dispose` does them in order: `_host.Dispose()`, `CurrentStage.SetPlayers(null)` (drops the `CarVisual`s), `GamemodeInstance?.End()`, `GamemodeInstance = null`, and only then `Gamemode.End()` — the factory release has to be last. `LocalRaceHost.Dispose` ends its server gamemode and then nulls the field for the same reason |
| Verifying an unload | never inside `Unload`/`End()`: the frames above are live roots, so a forced collection always finds the assembly alive. `PluginUnloadVerifier` does it from the host loop. Tests assert it through a `WeakReference` to the plugin's **assembly** after `GC.Collect` (`GamemodePluginUnloadTests`), never by trusting `Unload`'s return — there isn't one |
| Single-file publish | the release workflows ship `PublishSingleFile=true`, so every host assembly lives inside the apphost rather than beside it. Instrumentation must therefore never ask Mono.Cecil to resolve a host assembly: it rewrites the plugin's IL from the plugin's own metadata and imports the guard members from `typeof(CasAssemblyLoader)`, both of which need no disk. The rewriter held one exception — `target.DeclaringType.Resolve()` in `PatchMethodCall`, to tell a base call from a struct's instance method — and that single lookup broke every sandboxed load in a bundled build (`Failed to resolve assembly: 'NFMWorld.Library'`). Every `call` + `HasThis` now takes the declared-member path without asking, since `call` never dispatches whatever the declaring type is. Anything that adds a `Resolve()` back has to solve the bundled and browser cases first; `Assembly.Location` is empty in a bundled build |

### Plugin sandbox (CasCore)

Every plugin assembly loads through `CasAssemblyLoader` (`PluginAssembly.Load`), so a plugin only reaches what the
policy admits. `PluginPolicy` builds it: CasCore's default sandbox plus whatever the host marked `[PluginVisible]` /
`[VendorPluginVisible]`. `Unsafe` is denied outright, and TightPack's reader/writer primitives are named one at a
time — they carry their lengths, `Unsafe` does not.

| Gotcha | Rule |
|---|---|
| CasCore is a fork | `CasCore/` is a submodule on `uwx/CasCore` branch `nfmw`, carrying four fixes upstream 0.3.0 needs on this runtime: `base.Foo()` calls went through the static guard and were always refused, the JSON bindings name members .NET 11 no longer has, array intrinsic members were impossible to authorise (`T[]`/`T[,]` bindings and `ReadOnlySpan<T>.op_Implicit`), and instrumentation resolved a `call` target's declaring type, which fails wherever the host's assemblies are not on disk. Rebase all four on any upstream bump |
| Policy entries by token | `CasPolicy` identifies a member by **module handle + metadata token**, not by `MemberInfo` instance. Denying through a type-forwarder (`Unsafe` forwards to `System.Private.CoreLib`) removes unrelated members that share the arithmetic — filter to `DeclaringType == typeof(...)` |
| Array members have no token | Every array type's `.ctor`/`Get`/`Set`/`Address` reports `MetadataToken 0x06000000` in `System.Private.CoreLib`, so `MemberId` cannot tell them apart (or apart from each other). `CasPolicy.CanAccess(MethodBase)` branches on `DeclaringType.IsArray` before the token lookup and answers from `CasPolicyBuilder.AllowArrayMembers()`, which `WithSandboxedSystem()` sets. A policy built without it denies `new T[i, j]` and `arr[i, j]` while `new T[i]`/`arr[i]` still work — those compile to `newarr`/`ldelem`, not a member call |
| `T[]` in a binding signature | `typeof(T[])` cannot compile in `WithSandboxedSystem`, which is why the array constructor and `op_Implicit` lines sat commented out for so long. The parameter type is the open generic's own parameter: `typeof(ReadOnlySpan<>).GetGenericArguments()[0].MakeArrayType()`. `ReadOnlySpan<T>.op_Implicit(T[])` is enabled; `Span<T>`'s mutable equivalent is not |
| Accessibility is inclusive | `Private` ⊇ `Protected` ⊇ `Public`. `IncludingAllMembersOfType` binds public members plus public and protected constructors; any other protected member a plugin calls needs its own `[PluginVisible]` (`[method: PluginVisible]` on a ctor) |
| Generated TightPack code | it is ordinary plugin IL, so it only reaches the policy. TightPack's own runtime does the unsafe work internally, so `Unsafe` can stay denied: the generator emits direct calls to `TightPackWriter`/`TightPackReader`, whose `GetSpan` bounds-checks every access (`PluginPolicy.AllowTightPack`). A plugin also cannot construct a formatter of its own — `TightPackFormatter<T>`'s constructor is protected and no binding admits it — so it cannot put an entry into the host's static registration table under a host type's key; that is why `UnregisterAssembly` matches on the key alone (`DeclaringAFormatter_IsBlocked`) |
| Visibility levels | `Visible.Self` on a type exposes the type and members carrying their own `[PluginVisible]` — never private members. `IncludingAllMembersOfType` exposes the type's **public** members without a marker each; use it for a base class plugins derive from |
| `[UnsafeAccessor]` in probes | a probe reading a private host field this way compiles to a direct `ldfld`, which the policy must refuse; it fails as `InvalidProgramException` from CasCore's IL verifier rather than `SecurityException`, so assert "throws", not the type |
| Proving the sandbox | `NFMWorld.Gamemode.Hostile` has one probe per forbidden reach; `PluginSandboxTests` loads it like the game does and asserts every probe is refused. `AiPluginTests.CreateClient_PassesTheSandbox` constructs each real plugin's client gamemode, which no server-only path does. The test host declares its own plugin list, so probes never reach release output |
| Nothing may outlive the plugin | a plugin is only collectible if the host holds no reference back to it, and the cheapest reference to leave behind is a callback registered on state that lives longer than the race. So three passes over the **finished** policy close the whole class off, after `PropagateInheritedVisibility` (which admits overrides wholesale and would re-open them): `DenyHostEvents` denies every `add_`/`remove_` on every event of a host assembly — `IncludingAllMembersOfType` admits all public members, so `ObservableUnlimitedArray<T>.CollectionChanged` and `ClientSidePlayer.CarChanged` are otherwise reachable, not just the events that once carried `[PluginVisible]`; `DenyProcessLifetimeRoots` denies a by-name set of process-lifetime entry points (`Thread..ctor`/`Start`, both `Timer` kinds, every `ThreadPool` queue/register, `Task.Run`/`Delay`/`get_Factory`, `TaskFactory.StartNew` including the generic one, `TaskScheduler.UnobservedTaskException`, `Console.CancelKeyPress`, `SynchronizationContext.SetSynchronizationContext`); and `DefaultSandbox()` drops CasCore's `System.Diagnostics.DiagnosticSource` group, because `DiagnosticListener.AllListeners` is a static observer list that pins a subscriber. Deny **by member name on the built policy**, never by deleting a whole group: `Task` has to keep `FromResult` and `Timer` cannot lose only its constructors |
| Runs on the interpreter | the sandbox needs **dynamic code**, not a JIT. `PluginPolicy.Supported` is `IsDynamicCodeSupported`. Verification is not a JIT pass: `JitIlVerification` emits a call to a managed IL importer that walks `MethodBase.GetMethodBody()`, so Mono's wasm interpreter runs it. Measured in the browser under trimming: a real plugin loads, verifies, calls an admitted host member, throws `SecurityException` on `File.ReadAllText`, resolves an interface virtual call, and rejects a body corrupted into a stack underflow with `InvalidProgramException`. `IsDynamicCodeCompiled` is deliberately **not** part of the test — it is false on Mono wasm but only means "compiles code it did not see at build time" |
| Not everywhere | `LateBindingResolver` used to bind `RuntimeTypeHandle.GetInterfaceMethodImplementation` and `RuntimeMethodHandle.GetMethodFromCanonical` through `GetFunctionPointer()` in its static initializer; Mono provides neither, so the first `callvirt` threw `TypeInitialization_Type` and took every plugin load with it. It now answers dispatch through reflection (`Type.GetInterfaceMap`, a base-definition walk, the delegate trick for arrays), memoised per runtime type, so no runtime internals are needed. Collectible contexts are still desktop-only (`PluginLoadContext.IsCollectibleSupported`), so on wasm a plugin stays resident and one context per id is reused — which is why the sandbox context's `isCollectible` follows that flag rather than being hardcoded |
| Trimming | The published game is trimmed, and the sandbox binds framework members **by name** (`Console.get_In`, `Expression.Lambda`) and whole assemblies (`Assembly.Load("System.Linq.Queryable")`), none of which the trimmer can see. Without roots the first plugin load dies inside `PluginPolicy.Build` with "Could not find method get_In to add to binding for System.Console" or `FileNotFoundException`. `NFMWorld/PluginSandbox.linker.xml` roots exactly the assemblies `DefaultSandbox()`'s groups name and is imported by **both** heads (a new sandbox group needs its assemblies added there), and `PluginTypes.linker.xml` roots the host API plus the facades a plugin's own IL binds against. A trimmed app also disables reflection-based `System.Text.Json`, hence `JsonSerializerIsReflectionEnabledByDefault` in the head |
| `InlineArray4` element access | indexing one compiles to a BCL `InlineArrayFirstElementRef` helper that the IL verifier rejects (`BadImageFormatException`), so a plugin cannot read `CarPhysics.Scx/Scy/Scz` directly — add a summed accessor on the host instead (`CarPhysics.SummedWheelVelocity`) |

---

## Bot AI (`NFMWorld.Ai.*`)

A bot is `PluginAi`, attached by `BaseClientGamemode.AttachBot(id, player)` from `data/ais/<id>/ai.dll` and driven
from `PhysicsController.GameTick`. Two ship:

- **`classic`** (`NFMWorld.Ai.Classic`) — tactics (attack/repair/wasting choices, stunts) over a generated
  navigation driver in `NFMWorld.Library/Navigation/` (`StageNavigation` + `NavigationDriver`, created via
  `PluginAi.CreateNavigationDriver()`). The stage map is built lazily from real collision shapes (100-unit
  cells, per-layer supports, wall-blocked cells); A* routes to the owed gate, a measured profile
  (`NavigationProbe`) sets braking/turn speeds, and validated airborne links cover gaps between decks.
  For airchecks, filter both cached and new launches against the owed gate's lane. A car that loses
  height before reaching the deck can hold lift until touchdown if the probe validates that flight.
- **`el_stupido`** (`NFMWorld.Ai.ElStupido`) — a minimal node follower, used by the main-menu attract drive.

- **Aircheck entry window** — `VJumpSession` used to publish `Lo`/`Hi` as the crest speed of the first successful
  full-throttle trial ±3%, so a car even 8% under it (low power, short run-up) was treated as unvalidated and
  often missed. After the first non-boost success it now re-runs the same lane with the throttle capped at 90/80/70%
  of that crest speed and lowers `Lo` to the slowest entry that still lands (`NavigationProbe.EntrySweep`; the
  snapshot carries `JumpSpeedMin`/`JumpSpeedMax`). Measured on the Evil Clown racers-only race over 24000 ticks:
  first-try aircheck launches ~50% without it, ~60% with it, so it is a modest gain at the cost of three extra probe runs per
  candidate. Aborting a lane that is below `Lo` near the lip made things worse (6/17) and was not kept.
  `NavigationFreePlay_EvilClownRacersClearAirchecksOnFirstLaunch` (category `Slow`) measures it; count only planned
  launches at deck height, because bumps and recharge hops otherwise inflate the miss count several times over.
- **Air gates** — a checkpoint on the flight line more than 300 above the landing deck or 1200 above ground
  (`NavigationProbe.VJumpSession.FindAirGate`: ahead of the lip, within 5000 past the landing, 1500 lateral), must be
  flown through: a probe trial that only lands on the deck is rejected, and both the probe and the live driver
  (`NavigationDriver.PendingAirGate`) aim boosted flight at the gate and hold the boost until it is crossed. Evil
  Clown's gate 5 hangs above its deck; gate 7 needs the ground-relative check even when the landing is elevated.
  A gate whose support is the landing ramp (`OnLandingSurface`: unblocked support at the gate owned by the landing
  piece within 450 of the gate height) is skipped by `FindAirGate` and becomes `_rollGate`: the probe waits after
  touchdown for the car to roll through it, and fails the trial if it passes 800 past the gate without crossing.
- **Altitude hold** — when power/air checks on a raised landing fail, low-air-control cars (`Airc < 50`) try
  three more trials holding a deck-relative altitude (landing minus 300/400/500) with handbrake-entered air
  control and vertical-velocity damping; a trial succeeds once it has touched the landing and crossed the gate.
  The trials are limited to flights with a gate (`_airGate`/`_rollGate`) or stages with a raised checkpoint
  (`World.Ground - gate.Y > 1200`) so ordinary gap jumps are not converted into slow altitude holds. The live
  driver mirrors the same altitude target. `AircheckBank` cache keys carry `NavigationVersion.CURRENT_VERSION` beside
  the replay physics version; bump it when probe physics or the trial set changes.
- **Stunt choice** (`ClassicAi.Stunts`) — measured with `NFMW_BENCH_STUNTS=1` (a stunt ends at any contact or capsize;
  `Mtouch` alone misses roof landings): racer front flips capsized 41%, almost all either short of 300° (not enough
  air) or rolled on into a second flip, because releasing Up does not stop a flip — the pitch rate decays by Airs/2 a
  tick, so the car coasts `rate^2/Airs` more. The flip targets level ground, accounting for launch pitch and up to
  40 degrees of unwind on long flights. The landing
  does not straighten pitch against a flip coasting home (`FlipCoastsHome`). Low-airs racers (`Airs > 0` below 0.5)
  take only a long-jump tabletop (required airtime `60 × 0.5 / Airs`, 100 ticks for Masheen): roll toward 135°,
  abort the outbound roll on `Landing`, then reverse and stop on the coasting prediction (`rolled + rate·|rate|/(4·Airs) ≤ 10`).
  Airtime is predicted as
  `11 + 0.235 * -SummedWheelVelocity.Y` ticks: a flip needs 95 (finishes 95%+ from 90), a tabletop 60 (roll to ~175
  — the peak is `rolled + rate^2/(8*Airs)` while pressing back — then back to level; pays 30), and shorter jumps get no
  stunt. A stunt that overflows 98 sets `_xtpower`, which stops the drain for 100 original ticks (~300 at
  63 tps; 200 past +150), so on a lap with an aircheck (`NavigationDriver.LapHasAircheck`) Classic stunts
  at any power; elsewhere it still skips stunts at 95+. A jump the probe validated to a gate
  (`FlyingValidatedJump`) is flown without one, as the probe flew it. A finished
  tabletop skips roll straightening, which otherwise rolls on to the next upright at 360. Racing capsizes fell from
  579 to 193 (41% → 17%) over four lineups for about the same power; gates and finishes were 478/27 against 491/31, mixed
  per stage. Holding up+down (AB: no pitch, Down lifts by Airc a tick) through a tabletop extended air by ~20 ticks and
  made short tabletops finish 83–87% instead of 6–47%, but lowered race results in every form tried (always, short
  jumps only, low power only), so it is not used. Classic's air branch clears stale keys outside its own stunts, and a
  stunt in progress is finished even if navigation stops allowing one.
- **Cached rejoins** — when reconnecting to the same gate, try later route points from the gate back
  toward the car's projection. A shortcut needs clear ground across the car's width and must not skip
  a change of height. Below 75 power the shortcut radius is 3500 rather than 8000, except low-airs cars
  (`Airs < 0.5`) on raised-checkpoint stages and low-grip cars (`Grip <= 20`, top speed <= 285) on other
  stages, which keep 8000. A power-limited wide rejoin also rejects a shortcut longer than 3500 that points
  strongly backward from the car's nose (`align < -0.3`) in the first half of the route, or anywhere on the
  route for grip-19-and-up cars, which otherwise sends cars into a loop before the gate.
- **Bump surfaces** — `Bump` and `BumpySides` road boxes cost more to cross but remain traversable.
  The gate search widens its corridor at bumps to reach smooth lanes; smoothing, runoff and rejoin
  checks avoid cutting back across them. A road node on a bump targets a smooth shoulder when
  available, and the next segment starts where the previous one ended.
- **Recharging** — a racer short of power for a jump drives to a stunt ramp, up it, and re-plans after the
  hop. The attempt ends early only once the car has reached the run-up (`_rechargeArrived`): a far ramp
  facing the car already counts as "past the lip". `_wasteRampActive` must stay set while recharging, or
  the car circles the start of the run-up and never takes the ramp. The recharge goal is a line-up point at
  least 1200 units behind the approach along the run-up, stopping at the first blocked cell
  (`RechargeLineUpPoint`), and `LaneDrive` only takes over within 55 degrees of the ramp heading: aiming at
  the approach point from the side handbraked the car into a spin and both cut power gain. On Evil Clown this
  raised gates 303 to 320 of 384, finishes 11 to 12 and cut stalls from 68 to 18 across 16 cars. A ramp whose
  recharge ends with under 45 air ticks and under 90 power is blacklisted for 2400 ticks and skipped by the
  launch search.
- **Climbs and walls** — a gate at the top of a drivable road (`_climbLength > 0`) is never approached by
  a jump, and a car that falls off goes back to where the road leaves the ground (`ReturnsToClimb`).
  Driving up to it has no route, so stuck detection checks `_climbing` as well. A car outside the stage
  walls steers for the inside and holds one turn direction only while that is behind it. A non-wasting
  bot on a stage with no checkpoints stays parked.
- **Wall ends before a gate** — on the last leg the driver steers for the bend first while a wall still
  stands between the car and the gate (`BendStillAhead`); aiming at the gate pressed the car into the end of
  the wall. Within 2500 units of a gate more than 60 degrees off course, `ArcIntoGate` skips aim points beside
  a wall instead of dropping its speed cap, or cars orbit the lane end at full throttle. Applying either rule
  more widely (earlier bends, 9000 units) cost several finishes. Moving route bends away from walls did not help.
- **Ramp sides** — cells are 100 units wide, so the side of a banked ramp looks like a step of 125-300 between
  neighbours, the same as a steep slope. `StageNavigation.ClimbsFace` samples such a climb every 25 units and
  rejects it when no heights in between connect the two; both searches and route smoothing use it.
- **Road loops** — cached routes can cut a long out-and-back between nearby roads over clear,
  flat ground without skipping a checkpoint . A cut starts after a corner piece, never
  across it. A ramp inside the loop is skipped only when the loop is over 60,000 units (a ramp recharges
  the car, which is worth a short detour) and the far end has only ground above it. The cut test probes
  without filling the cell cache: cached cells change how far later searches get per tick, which reshuffles
  results on stages that have no cut at all. The 4DV racing benchmark
  allows 36,000 ticks for its two laps; `NFMW_BENCH_TICKS` still overrides the limit.
- **Launch steering** — the wheel moves 2 degrees a press, and on a ramp face every swing back scrubs
  ~25 speed. The old launch steering chased errors of 0.25 degrees, alternating left/right each tick,
  so centred cars took Evil Clown's second aircheck at 85–150 instead of the probe's validated 200+.
  A car on the launch ramp within its radius of the lane does not steer at all (`OnLaunchRamp`); the
  flat run-up keeps its fine corrections, which cost nothing there and hold the lane. Takeoffs rose to
  190–253; in the six-car aircheck test first tries went 14/18 → 22/26, attempts per second-aircheck
  run 2.8 → 1.5, and gates in 24000 ticks 71 → 119.
- **Entry speed** — a validated jump's upper speed edge is where the flight starts to clip overhead
  geometry (Evil Clown's net, ~5000 past the second aircheck ramp, stopped an Audi at 275 against a
  273 window top at ~2950 up). Run-ups aim 70% into the window (`JumpEntrySpeed`). In an isolated
  single-car sweep that cut 25–30 ticks off lead oxide, Audi and Max Revenge clears with none lost.
  In 24000-tick Evil Clown races the low-Airc lineups (Formula 7 + Lead Oxide; Lead Oxide + Max
  Revenge + Formula 7) got past the second aircheck (13 and 9 gates against 7 and 7) and the 7-car
  lineup finished 2600 ticks sooner, while the 4-car lineup (19 vs 23) and the six-car aircheck test
  (101 vs 119 gates) did worse. Single races swing that much on their own; treat it as a lean, not a proof.
- **Low power at airchecks** — the remaining Evil Clown misses are power, not air control. Top speed
  scales with `0.5 + power/196`, so Lead Oxide needs ~75 power to reach its 252 entry, and Formula 7
  only ever validates the reverse ramp. Power drains `P^3 / powerloss * stage powerloss` a tick on the
  ground (none in the air or under `_xtpower`), so it falls fastest near full; the run-up gap jump pays a
  tabletop only to Airs 1.2+ cars (a 60-tick roll out and back cannot reach 135 at Airs 0.9–1.0).
  Keeping power topped up on aircheck laps, plus releasing lift once above an owed air gate, raised the
  eight-lineup Evil Clown race total from 122 to 142 gates (Lead Oxide + Max Revenge + Formula 7:
  9 → 15; two Formula 7s: 9 → 23), the six-car aircheck test from 101 to 105, and Max Revenge + Audi
  finished in 16040 against 19273. Stunting at full power everywhere cost the stock benchmark Radical
  (DNF) and ~2700 ticks each on Gunrun and 4DV, hence the aircheck-lap limit; with it the stock times are
  unchanged except Let the Dream (9982 against 9304). Below the power a jump needs, the probe fails each
  5-power bucket in turn (~430 ticks per probe) and recharge
  picks short hops it cannot reach speed for. Tried and dropped: treating a failure at higher power as
  final (stranded Radical One at the first aircheck), skipping tabletops by Airs (cleared 44/70 in
  the sweep against 57/70), recharging off the failed ramp (never triggered), aiming 30% into the
  window (neutral), and making the approach race the cached gate route instead of a staging point or
  launch hold while the probe runs (95 gates against 144). Those detours are real — after gate 6 the
  hold point sends cars around the straight's gap at 145 — but following the cached route led into
  new stalls at the turn onto the straight.
- **Elevated-gate lanes** — with an elevated goal gate the driver steers for the gate's lane from any
  distance, and takes the lane's direction from the gate's yaw. The yaw does not say which way the gate is
  crossed, so the lane is flipped to face the gate from the car; without that, cars leaving Evil Clown's
  gate 6 steered for a lane pointing away from gate 7 and hit the north wall at full speed. Corner braking
  also skipped every corner on a route to an elevated gate; now only the climb is exempt. The car then
  turns onto the straight.
- **Elevated roads** — Classic traces the road backwards from a high checkpoint to distinguish a
  continuous climb from a jump. It lines up before the slope and holds a steady speed on the climb.
  Fair Ground's four laps get the same 36,000-tick benchmark limit as 4DV.
- **Aircheck preparation** — PvP prepares the local bot roster after spawning, before countdown.
  Editor radpacks include stock-car launch results (successes and failures, power 60–95 in steps of five).
   Missing results, including custom cars and older stages, are simulated at load and saved under
  `cache/airchecks` in the VFS write root. `AircheckBank` keys on stage and model gameplay identities,
  replay physics version and `NavigationVersion.CURRENT_VERSION`; bump that when probe semantics change.
- **Shipped stages' navigation is baked** into `NFMWorld.Library/data/navcache/*.nav` (cells, gate routes, launches,
  stock-car airchecks) by `NFMWorld.NavCache.targets`, so web does not simulate it at load. The files are checked in:
  commit them with the change that rebaked them, and rebuild to resolve a merge conflict. A bake runs only when the
  stage, a part it uses (listed in the file's header), a stock car, `NavigationVersion.CURRENT_VERSION` or
  `SavedTimeTrial.CURRENT_VERSION` changed. **Bump
  `NavigationVersion.CURRENT_VERSION` with any change to what cells, gate routes, launches or jump probes come out as**;
  nothing hashes the code. `StockNavigation_ShippedCache_IsWhatTheCurrentCodeBuilds` fails when it was forgotten.
  `-p:NfmwBakeNavigation=false` skips baking.
- **Published stages** get the same file from the archive: `StageNavigationBaker` bakes missing and outdated ones after
  every start, and a stage when it is published, through `validator navigation` in low-priority processes, into
  `navigation/` under the storage root. It must stay outside the radpack, because a stage's id is the hash of its bytes. `RacePhase` fetches it with
  `ContentCache.PrepareNavigationAsync` from `/assets/{hash}/navigation/{version}`; a game of another version
  gets a 404 and builds its own. Unlisted stages are baked and served too. `ArchiveDbContext` queues an asset that became
  downloadable on save; code that saves inside a
  transaction must call `EnqueuePublishedWork` after the commit.
- **Lift above an air gate** — boosted flights hold AB while an air gate is owed, but only while the car
  is below the gate (`belowAirGate`). A Radical One whose angles had flipped after a capsize recovery
  (`Pxy`≈180) left the reverse ramp at a validated 169 and, held in lift, passed 1300 over the gate and off
  the deck, every lap, until its power ran out.
- **Gate pace** — on flat approaches, bends under 90 degrees within one cell of the straight line
  do not trigger braking. Boosted run-ups respect the validated entry speed, and a new checkpoint
  clears the previous jump's cooldown. A crawling driver can recover after two slow 60-tick samples.
- **Wide corners** — at 75+ power a racer looks further through checkpoint exits, carries full speed through
  flat bends up to 105 degrees with 2500 units of clear runoff, cuts gate corners and rejoins cached routes up
  to 8000 units ahead. Below 75 power the full wide corner handling goes to low-airs cars on raised-checkpoint
  stages (`LapHasAircheck`), very low-grip cars (`Grip < 19`) anywhere, and cars with `Grip <= 20` and top speed
  `<= 285` on non-raised stages; higher-grip cars on raised stages get only the extended checkpoint look-ahead
  (`Grip <= 22`). The driver caches runoff checks until the navigation revision changes.
- **Gate arcs** (`NavigationDriver.ArcIntoGate`) — on clear flat ground the last turn into a gate is the
  circle tangent to the car's course that reaches the opening, radius `d / (2 sin θ)`. The turn starts when
  that nears the tightest circle the car holds at its speed, and the car brakes only if no circle fits. It
  aims off the gate's centre only as far as it must: always taking the widest circle left cars off line for
  the next ramp (Evil Clown 15 → 12 gates). For powered cars with top speed ≥ 295 on a near-straight
  approach (`approachDot > 0.92`) with a clear line, the arc targets the gate centre and caps to the
  centre-circle radius instead of choosing an off-centre opening. A grounded car that arms in the gate mouth
  then recedes 800 past a closest approach more than 500 from the centre starts a fresh approach when that
  approach was under 1.25 km or the car is still moving above 225 speed; a close-approach recovery drifting
  away slowly beyond 3.5 km turns around on a tighter radius. The benchmark's `gateMisses` counts one missed
  checkpoint per owed gate total: the car enters the gate mouth envelope (within 4 km horizontally, and vertically
  within `Height/2 + 1000` when inside `Width/2 + 200`, or `Height/2 + 300` when within `Width/2 + 700`) and
  then leaves beyond 8 km without registering it, mirroring `RaceAnnouncer`'s checkpoint-missed rule. Incidental
  plane crossings on another road/deck or range approach loops that stay near the gate are not misses. Judge steering
  changes on several cars; one car's finish time swings by thousands of ticks. Whole-route splines and a
  global steering cap were tried and dropped: neither beat the baseline consistently.
- **Barriers** (`NavigationDriver.BarrierBetween`) — `tside` rows wall off long roads (Space Walk). A car
  beside one must not rejoin the cached route or aim at the gate through it, and the gate search only counts a
  cell as arrived with no barrier between it and a ground-level gate. The way round can be far longer than the
  straight line, so each failed gate search doubles the next one's budget (up to 16x) until the gate is
  crossed. Sixteen cars solo on Space Walk: 194 → 274 of 336 gates, 413 → 94 stalls. Still open: beside gate 3
  the search offers jump pads a slow car cannot clear (dropping lips after three tries, or stopping while
  searching, did not help).
- **Ramp steering** (`NavigationDriver.LeavesOverLip`) — any steering on a ramp face scrubs speed: tapping the
  wheel up a `takeoff` left 61 of 229 at the lip, while being 300 units off centre or 4 degrees off line cost
  nothing. A car whose line leaves over the lip within about 6 degrees does not steer. Sixteen cars over 33
  stages: 495 → 506 of 528 finishes.
- **Jumps over barriers** (`FallsShortOfBarrier`) — on takeoff towards a barrier the route crosses, the car
  works out from its real speed whether it clears the far side (gravity 0.8 a tick squared, constant forward
  speed), and holds aerial bounce instead of a stunt only until it does. Barrier walls stand about 1000 high,
  far above what is drawn, so the height is probed. This gets cars over at 50 power; stunting for power on
  such laps, as on aircheck laps, did not help.
- **Walled exits** (`NavigationDriver.ExitSpeed`) — cars cut corners and cross a gate still owing part of the
  turn. Where the next leg starts straight between barriers, the gate is taken slowly enough for the rest of
  the turn to fit. Posts, bent exits, gaps under a car's width and exits with a ramp in the first 10000 units
  (Fair Ground gate 2 needs the run-up) are ignored.
- **Benchmark noise** — the gate search depends on which grid cells are cached, so any extra `GetSupports`
  call reshuffles every stage (Evil Clown moved 295 → 241 gates with no change in behaviour). Measure with
  `ProbeSupportsAt`, and check that stages a change cannot reach stay identical.
- **Racing-only PvP** skips opportunistic attacks as well as dedicated wasters. Otherwise a racer can
  abandon the gate for an intercept even when wasting cannot win the race.
- **Opt-in wasters** — in PvP `constraint=both`, a car opts into wasting when its top speed is under 72% of the
  best opponent's, its acceleration under 62%, or it has `airc <= 10` (King, Masheen), since it cannot land
  stunt-gated gates. Every waster (opt-in and pure) hunts a live opponent immediately: a target ahead of the nose
  is preferred, a clearly closer target is taken over every original tick (65% score hysteresis), and the target
  persists until wasted/left (the 240-original-tick expiry is **not** decremented). Choosing a target no longer
  waits on `WastingOpened`/power, so a waster does not spend the race opening or looping ramps while opponents pass
  it; power ramps only remain as the no-target patrol fallback (blocked for 180 ticks when the run-up has no
  ground route, so the car keeps driving instead of stopping). Cars with `Airs < 0.5` (Masheen) cannot flip, so
  they skip flips and air-boost handbrakes entirely (`ClassicAi.Stunts` gates flips on `Airs >= 0.5`, and
  `NavigationDriver` only enters air boost when `AllowStunt` is true); outside wasting they still use the
  long-jump tabletop described above.
  The lead point is target velocity × min(halving-time, 45 ticks), capped at half the gap and projected onto a
  support near the target's layer. Within 14000 units, if every cell along the line has its nearest support
  unblocked (`InterceptLineClear` probes cached supports), the driver pursues directly (`InterceptPursuit`). A
  target moving above 35% of the waster's top speed gets the handbrake chase. A slower one is rammed against the
  turning circle: a constant-lock arc reaches bearing θ at distance d only if R ≤ d / (2 sin θ), with R from
  the car's measured `NavProfile`. If R fits it steers at full throttle; if only a slower R fits it brakes to
  that speed; if none fits it drives straight out. A parked target behind the car gets a run-up first (long
  enough to return at ~85% of top speed), and a waster pinned against its target at walking pace reverses out
  to reopen the gap. Steering straight at a parked car from inside the circle orbits it forever, which is what
  `NavigationWasting_MasheenRamsStationaryTarget` guards (sweep, impact speed). Otherwise A* routes to the lead; lead
  updates do not abort an in-progress intercept search, finished routes replan every 24 ticks or 1500 units, and
  a failed intercept route marks `Unreachable` for 120 ticks while still using direct pursuit — never the old
  240-tick gate-patrol cooldown or a brake stop. Wasters patrol ground checkpoints only when no live target
  exists. Repair needs an active fix hoop (`HasActiveFixHoop`) and no longer suppresses the attack target:
  a reachable hoop goal outranks the intercept, otherwise the waster keeps hunting. `MasheenInBothConstraint`
  uses an all-moving all-bot roster under `constraint=both` and asserts credited rams, stable target and zero
  stunts; `NavigationWasting_MasheenWastesOpponent` uses `constraint=wasting`;
  `NavigationWasting_KingInBothConstraint` (all-moving roster) pins King's hits/idle/target stability;
  `NavigationWasting_MasheenInBothConstraint` does the same for Masheen; `NavigationWasting_KingOptsIntoWastingInMixedRace`
  pins the opt-in check. A racing-only test grid must not contain wasters:
  `NavigationFreePlay_MixedGridTakesRampAndContinuesToGate` uses `maxrevenge` for that.
- **Planner budgets** — every grid search caches supports/heuristic/clearance per search and runs in
  deterministic slices (120 expansions / 16 new cells / 1200 work moving; 600 / 64 / 10000 stationary, or for a
  car with no route once a search passes 1200 expansions or has been retried with a larger limit; intercept
  40 / 4 / 400 moving, 120 / 10 / 2000 stationary), so tick cost is independent of map size and wall-clock speed.
  The intercept slice is deliberately tight; the racer slice had been cut to 48/5/600, which starved route planning
  on stock stages (gate waits of 500+ ticks) and was restored after the stock benchmark. Failed searches wait until
  `_retryTick` (600 ticks; 120 for intercept) instead of re-initialising every tick; the next-route preplan was
  removed because it clobbered the live search state; a goal change keeps the previous route on screen while the
  new one is planned, so growing search work never brakes the car.   A gate-to-gate change drops the old route so the next checkpoint is planned fresh; a
  `no ground route` failure retries after 30 ticks so a car cannot sit without a plan after a
  checkpoint. Expansion caps are
  `clamp(distanceCells × 40, 5000, 60000)` (intercept 40000); `TryPlanSlice` drops work above those limits and
  reports `Unreachable` rather than spinning.
  The search reopens nodes (4 expansions a node on average, 22 at worst) because its heuristic is weighted. Do not
  "fix" that casually: closing nodes, limiting reopening, raising the cell budget and a shared cost field per gate were
  all measured over 1872 races. Each changed the routes and brought back 2-17 gate misses, and the field cost more CPU
  than it saved, since bots mostly follow the cached gate routes. Speed it up without changing which routes it finds.
  `NavigationFreePlay_EvilClownRacersClearAirchecksOnFirstLaunch` is tagged `Slow` (about 60 s) and uses a loose
  35% first-try bar; the sample is 14-20 launches and swings a lot.
- **Stock benchmark** — `NavigationBenchmarkTests.StockAndComplexStages_Benchmark` (`Benchmark` category, about
  30 s) runs PvP `racing` (two-car) and PvP `wasting` (three all-bot cars: radicalone, king, masheen) over 11
  stock nfm1/nfm2 stages plus `mp/evil_clown`, with `NFMW_BENCH_STAGES` / `NFMW_BENCH_MODES` /
  `NFMW_BENCH_TICKS` / `NFMW_BENCH_TRACE` overrides. Pre-rewrite Classic (`1b3de761`) at 12000 ticks finishes
  9/11 stock races (4.1k–10.7k ticks) but only clears 2 Evil Clown gates; current finishes 5/11 stock
  (nfm1/1 6189 vs 5515, nfm1/4 6935 vs 5128, nfm2/1 4554 vs 4066, nfm2/6 5371 vs 6555; slower on nfm1/2,
  nfm1/8, nfm2/3, nfm2/10) and clears 11 gates / 1 lap of Evil Clown. Current wasting resolves every stock
  stage in 1.0k–3.3k ticks (21–99 credited hits) against old 1.2k–12k+; it therefore beats old on Evil Clown and
  wasting, while stock racing still needs planner work (route direction/U-turns are the remaining gap).
- **Wasting mode** — a classic bot whose gamemode is Deathmatch, or PvP with `constraint=wasting`, ignores
  checkpoints. Bots read the rule through `PluginAi.GamemodeId`/`GamemodeConfig`, not a hardcoded race id.
  Normal racer PvP/`both` behavior is unchanged outside the opt-in waster list above.
  When stage walls are closing, racing is over: the driver ignores gates and intercepts the nearest opponent.

| Gotcha | Rule |
|---|---|
| Generated navigation | Classic no longer follows ordered path nodes: `StageNavigation` (lazy, per stage) probes real supports per 100-unit cell (roads, ramps via dense `ShapeRamp` probing, mesh ground faces; walls mark cells blocked; the ground plane is the fallback layer). `NavigationDriver` A*/pure-pursuit routes to `Checkpoints[CurrentCheckpoint]` only - author tags are tie-break hints at most, never support. Debug live with `r_ainav off|all|<slot>` (RacePhase overlay).   Gate-to-gate ground routes are precomputed once at stage load (`StageNavigation.WarmUpBlocking`/`AdvanceWork`), per gate, from the authored `Nodes` walk refined **segment by segment** (`RefineNodeWalk`): each node-to-node step gets its own corridor A*, then a corridor-free detour search (100k expansions) when it is not a ramp step and its checkpoint is not raised above the start. Only a step no ground search can link stays a straight line, recorded in `GateRouteGaps`; one jump never costs the rest of the gate. Stock nodes sit at ground height even on decks, so the search starts at the height the route arrived at (any height after a straight jump step), may drop off an edge (up to 3000), and only checkpoint nodes constrain the goal height. A `FixRoadStart` with no `FixRoadEnd` before the gate is skipped alone (Ghosts' trailing one used to swallow the start straight), and a single-lap stage walks gate 0 from the first node rather than the unused last-gate wrap.   `GateRoutes_CoverEveryGate_StraightOnlyAcrossJumps` requires a route for every gate of the benchmark stages and fails on any straight step the line itself could drive on the ground. A `Ramp` node immediately after a checkpoint that backtracks toward the previous node is pruned from the walk. A car crossing a checkpoint starts following the cached route immediately instead of waiting on a fresh A* search. `TryUseCachedGateRoute` joins at the point ahead of the closest segment, never behind the furthest point that car already reached on that gate's route (a hairpin's two legs are close enough that a nearest-segment rejoin drove Arrested's cars round the turn for 3000+ ticks), and only at a point within 600 of the car's height (a car landing short of Evil Clown's deck gate otherwise rejected the whole route). Stages with no usable authored circuit keep runtime A*; runtime A* also remains for off-route recovery, moving waster intercepts and car-specific jump approaches. The gate corridor is pre-built during countdown (`StageNavigation.Prepare`, drained by `PhysicsController`, profiles warmed there too); editor publishes embed the computed map as optional `NavCacheData` on the radpack track payload (VersionTolerant trailing field, excluded from gameplay keys via `[TightPackIgnore]` on the loader), imported on stage load. The cache carries the gate routes and their straight gaps too (`NavCacheData.GateRoutes`, one per checkpoint; `ExportCache` builds them first if missing), so a packaged stage skips the load-time build. `StageNavigation.CacheKey` hashes every piece, AI node and checkpoint (position, rotation, kind, model) plus `Nlaps`, prefixed by `NavigationVersion.CURRENT_VERSION`: bump `NavigationVersion.CURRENT_VERSION` whenever the support probe or the gate-route build changes, or published stages keep importing routes built by the old code. `Navigation1_Cache_CarriesGateRoutesAndRejectsMovedNodes` pins both. |
| Standings | `PvpGamemode` (client) calls `CheckPointHelper.CalculatePositions` once per tick, after the checkpoint crossings, so `Placement` drives the HUD's position column. It runs only when there is more than one player. `ClassicAi.RankCars` recomputes the same permutation for its own use and is deliberately separate, so a bot never owns the race's order |
| Tickrate | both AI plugins run at the client's 63 tps. `ClassicAi` gates only its bookkeeping counters on `Physics.OriginalTicksPerNewTick` (the original's `tick.fraction >= tick.scale`); `ElStupido` does not gate at all. Anything that must line up with the original's 21.4 Hz has to go through that gate, not a bare tick count |
| Racing line | Corridor LOS smoothing (swept-safe, headroom-checked so a shortcut cannot pass through an overhead deck) plus a measured profile (accel/brake/turn radius on a flat probe stage, cached per car) sets braking before curvature; pure-pursuit lookahead is speed-scaled and segment progress is monotonic. |
| Sliders | Small track blocks in clusters (Space Walk's slalom) are blocked cells, and a route grid corner beside one is a real corner, not grid jitter: `LaneDrive` caps corner speed at 0.6 of top speed when an adjacent cell is blocked by a `slider` piece (`TightPassage` / `IsSliderBlockAt`). |
| Gates | Only the gamemode advances checkpoints (`CheckPointHelper.HandleCheckPoint`, box shared via `CheckpointBox`). NearGate = within braking distance + 2 lengths along the route; MissedGate latches when the car recedes from its closest approach without progress, and the same gate is re-targeted. With no gates a non-wasting bot stops (Unreachable) rather than inventing a route. |
| Stuck recovery | 15-tick samples, 4 without movement (and under 8 degrees of heading change) start a swept-safe reverse arc (at most 40 ticks, only with support behind); never triggered while legitimately stopped with no route. Unexpected airborne landings reacquire from actual wheel support; failed validated jumps reset to a re-approach point behind the lip. |
|Repairs|`NavigationDriver.Hoops.cs`. Over 50% damage (`WantsRepair`) a bot keeps its gate as the goal and takes hoops from the racing line: `AimThroughHoopRamp` lines up with a ramp on the route that leads to a hoop, and `HoopFlight` replaces the stunt with a level flight that holds lift while it would pass below the centre. `HoopProbe` simulates each car model over each such ramp at 12 entry speeds with the same `HoopFlight` controls, only once a bot is damaged and inside the shared probe budget, so ramps the car cannot use are ignored and fast cars slow down for the others. Only a hoop that can be driven through is ever a goal of its own. A detour (`PlanHoopDetour`) is the last resort: over 80% damage for 900 ticks, no usable hoop ramp met on the car's own line, at most 15000 units extra, and never past the owed gate. Measure with `NFMW_BENCH_DAMAGE=90` (`NFMW_BENCH_DAMAGE_EVERY`, `NFMW_BENCH_HOOPS=1`).|
| Survival | a car over 50% damage does not start attacks; it races for the line instead |
| Y axis | `Position.Y` is height *below* `World.Ground` and `CarPhysics.Scy` is positive downward; the original's `car.y`/`wheelSpeedY` are the other way round. The stunt take-off and landing triggers both sum `Scy`, so check the sign against a real jump |
| Controls are ours | `Control` is not cleared between ticks — every bot must write Up/Down/Left/Right/Handb every `RunAi()`, or the car keeps its last input |

---

### Plugin SDK and templates

- `templates/gamemode` and `templates/ai` are submodules of the GitHub template repos
  `needforrewrite/NFM-World-{Gamemode,AI}-Template`. A change to the plugin API must keep them building.
- `NFMWorld.PluginSdk` packs reference assemblies of everything built from this repo, the TightPack generator and the
  deploy target. `.github/workflows/plugin-sdk.yml` publishes it with nuget.org trusted publishing: a prerelease per
  `master` push, a stable version per `v*` tag. It needs the `NUGET_USER` repository variable.
- Check a template against local changes: `dotnet pack NFMWorld.PluginSdk -c Release -p:PackageVersion=0.0.1-local
  -o artifacts`, then `dotnet build templates/<kind> -p:NfmWorldSdkVersion=0.0.1-local
  -p:RestoreAdditionalProjectSources=<repo>/artifacts`.
- Console commands `gamemode <id>` and `ai <id>` (`DevPluginCommands`) race a locally built plugin and reload it on
  each run.

### AI parameters and archive AIs

- A plugin declares settings with `[assembly: AiParameter(name)]` and reads `PluginAi.Parameters`. `Values` (an array)
  makes a dropdown in the campaign editor; `Min` and `Max` make a slider with `Increment` steps resting at `Default`.
  `CampSpots = true` lists the stage's camp spot ids to choose from.
  Ranges only shape the editor: a file may hold any value, so the AI still parses defensively. A roster entry
  picks the AI and settings with `ClientSidePlayerInfo.Ai` (`AiSpec`); `AttachBot` honours it over the gamemode's id.
- `ClassicAi.Style.cs` applies the settings on top of the navigation driver, and a bot without settings must drive exactly
  as it decides. `hunt` and `camp` become `NavigationIntent.Destination*`; `roadFollow` and `ramps` become route styles;
  aim lag, steering tolerance, turn style and gas pauses bend the finished decision, never during a jump run-up or a
  recovery. A hunt that has started ignores the power minimums, because driving backwards earns little power.
  `NFMW_BENCH_CAMPAIGN=1` runs the navigation benchmark with each campaign stage's settings; its player never moves, so
  rubber-banded bots wait and hunters turn back. `NFMW_BENCH_PLAYER=drive` has an AI drive the player's car,
  `NFMW_BENCH_CONSTRAINT=both` allows attacks, `NFMW_BENCH_MISSES=1` (or `path`) prints what a bot did when it missed a
  gate, and `NFMW_BENCH_AI_DROP=roadFollow,…` leaves settings out. `nonRacingPasses` counts gates passed while wrecking,
  hunting, attacking, wasted or after the player finished. `knockedPast` counts contact-affected approaches: a hit
  during the approach or within five seconds before it began; this flag lasts until the gate is crossed. Neither
  category is an unforced `gateMisses` failure. Contact attribution uses damage credit, not proof that contact caused
  the miss; stalls and incomplete races remain visible. Compare whole runs: any change reshuffles these races, so a single
  miss appearing or going proves nothing.
- `NavigationIntent.Waiting` tells the driver a bot is off the gas on purpose, so stuck recovery leaves it alone.
- `StageNavigation` reads sculpted terrain, the sea (blocked, cars drown there) and pitched, rolled or scaled pieces.
- `ClassicSettings` holds the original `Control.java` stage/car flags; defaults leave the driver alone. Stage
  node-index route rewrites were not ported.
- Campaign stages use `ai(id)`, `aiparam(key,value)`, `carai(car,id)` and `carparam(car,key,value)`.
- An AI id `archive/<sha256>` is a `RadpackType.AiPackage` (website upload of `.dll` or `.radpack`, sandboxed on
  load). `CampaignPhase` downloads it before the race.

---

## Car damage visuals

- `MeshDamage` (`nfm-world/Mad/Renderer/Renderable/Mesh/Utils/`) deforms a car's mesh on collision events and
  darkens body polygons through `CarVisual.Bfase`. The dent is capped to 35% of the model's bounding radius
  (never the full `Clrad`, which covers whole custom cars), falls off smoothly from 1.25× at the contacting
  wheel to 0.10× at that radius, varies only 0.75–1.25× per vertex, and the per-hit step is capped at 20%
  of the radius. Glass deforms with the body; a hidden outline polygon (`GlassDamage`'s tracker) carries
  the deformed window frame so rebuilt shards stay attached.
- Roof squash uses the same orientation test as `CarPhysics.Regy` — exactly one axis flipped — and runs only
  when a point actually moved, so an upright landing no longer chips the car. A missing `msquash` stat falls
  back to 7, and each pass is bounded by the remaining `msquash` budget.
- Glass shattering follows health rather than impact: `CarVisual.GameTick` feeds
  `CarPhysics.DamagePoints / Stats.Maxmag` to `GlassDamage`, which swaps each glass polygon for
  `GlassShatter.Build` output at per-window random thresholds. Stage 1 cracks the intact pane; later
  stages replace it with jagged fragments attached along the window perimeter (the centre is open),
  and the fragments recede toward the rim as damage rises. Split widths, tip depth/direction and dropped
  pieces are randomized so the result is not a uniform starburst. No piece ever leaves the window plane.
  `GlassShatter` is pure geometry in `NFMWorld.Library/Mad/Rad/` and is unit-tested.
- Sharding changes the polygon count, so `CarVisual.Bfase` is reallocated with `Mesh.Polys`.
  `MeshDamage.NewCar` restores both and calls `GlassDamage.ResetAfterRepair`; `Chips` and `Flames` size
  their buffers from `GlassDamage.MaxPolyCount` (`GlassShatter.MaxPolygonCount` per window).

## Car cosmetics

Visual only: `CarCosmetics` (`NFMWorld.Library/Util/CarCosmetics.cs`), saved per car in
`data/cfg/car-cosmetics.json`, carried on `BackendCar.Cosmetics`, the identity packet, the race roster and
ghosts. Every value from a file or the network goes through `CarCosmetics.Normalize`. A replay stores it
*after* the `SavedTimeTrial` body, so older files still load.

- **Ownership** — `CosmeticEntitlements.Restrict` (`NFMWorld.Library/Cosmetics/`) says what a player may wear.
  `CarCosmeticsStore.Get` returns the restricted cosmetics (the client's `CosmeticInventory`, cached in
  `data/cfg/inventory.json`); `GetSaved` returns the raw choices and is only for editing, so a locked choice is
  not erased. The INVENTORY page only lists what is owned; everything is worn and edited in CUSTOMIZE CAR.
- **CUSTOMIZE CAR and INVENTORY** — both draw `UiState.Garage.SectionControls`: `MainControlCount` controls in the menu,
  then the options for the side panel. `ControlCursor` indexes that list; negative values are the paint presets.
  CUSTOMIZE CAR has a tab per `GarageCustomizeSection`, each a list of slots (`GarageController.AddSlot`): what is worn,
  its colours as swatches, and the options of the selected slot in the panel. Opening a slot (`_openSlot`) replaces the
  list with the tiles of that slot's items. Every change rebuilds the list, so find controls by id. Activating an
  INVENTORY tile opens the slot it is worn in (`CustomizeWith`).
  SHOP (garage home) and ACHIEVEMENTS (main menu EXTRAS, `GarageController.ShowAchievements`) are the same page on a
  tab outside `UiState.Garage.ListingItems`, without the tab row. `GarageController.AddTiles` makes one tile per
  option; activating the worn one returns to option 0. Item id 0 is a style everybody has. Items the
  car cannot wear have no tile there. Pictures: `CarThumbnails.RequestItem` bakes paint and outlines on a sample ball and
  skins on their car; `CosmeticIcon` draws trails, skids, dust and wrecks, so a new `TrailStyle`/`WastedStyle` needs an
  icon there. Harness views: `garage` (fixture) and `garage-inventory-live` (the real controller).
- **Admin preview** — the item form (`_CosmeticFields.cshtml`, `cosmetic-form.js`) frames the preview build at
  `?preview=cosmetic&hash=<stock car>&item=<kind;RRGGBB,…;value>` and posts later changes as `{type:'preview',
  mode:'cosmetic', …}`; `ArchivePreviewPhase.Cosmetic.cs` changes the car in place. `CosmeticPreview` parses the item
  and decides what it looks like, for this and the inventory's thumbnails, so a new `CosmeticKind` needs a case there.
  A wheel awaiting review is not public, so the form sends its bytes along (`file`/`fileHash`); only the preview head
  reads those. Skins come from `/assets/stock-skin`, because that head ships no car models.
- **Items** — the catalog, grants, drops, Madness Points shop, stats, achievements and Ko-fi webhook are in the
  archive (`NFMWorld.Archive/Inventory/`, `/admin/cosmetics`; settings in `ops/README.md`). The lobby restricts
  every identity against `/inventory/account/{id}` before relaying it, so never relay what a client sent.
  Drops are multiplayer only; every `GM_HMAC_KEYS` id is trusted for them unless `LOBBY_DROP_KEY_IDS` narrows it.
  A wheel is wearable only once an admin creates an item for it. No trading.
- **Trying items** — the debug-build console command `unlock_cosmetics` toggles owning every cosmetic on this client
  (`CosmeticInventory.Debug.cs`): the archive's items from `GET /inventory/catalog` for staff accounts, or built-in
  stand-ins for everyone else and when the archive is older. Nothing is granted, so the lobby still strips them for other players.
- **Deployed preview** — the item form frames `Archive__GamePreviewUrl`, and play.nfmw.net changes only with a stable
  release. An archive newer than it shows cars without their items, or nothing once the radpack format moved on.
- **Earned items** — `InventoryItems.Seen` is false until the owner leaves the inventory page (`POST /inventory/seen`);
  a purchase is granted as seen. `GET /inventory` carries `Owned` (how it was obtained, new or not), and the client
  announces the difference from its cached inventory (`InventoryRewards.Between`), so any refresh can announce.
  A notice with an `Unlocked` heading gets the flourish (`UnlockFlourish`: slide, rays, confetti by rarity) and
  `data/sound/ui/unlock.wav`; `OwnedItemInfo.Achievement` names the achievement. Harness: `garage-unlocks`.
  `CosmeticInventory.Show` is the popup: its picture is drawn in any phase (`CarThumbnails.RenderNotices`), and
  CUSTOMIZE needs the current phase to override `BasePhase.CustomizeItem`.
  `CosmeticInventory.CheckAfterRaceAsync` refreshes twice after an online race, because the lobby reports it
  meanwhile. `GET /inventory/achievements` is the tab's progress; `AchievementStats` words the stat keys.
- **Achievements** — the list is `CosmeticCatalog` (name, stat, threshold, reward item); every one counts a `UserStats`
  key, and only races with two signed-in humans add any, apart from campaign runs. `RaceStatsTracker.Observe` finds
  `RaceFeat`s from relayed car states on the game master, the lobby forwards them by name, and the archive stores
  known ones as `feat:<name>`. Conditions on a whole race (car, stage, time) are `RaceGoals`, stored as `goal:<key>`;
  word a new one in `AchievementStats.Goals`. Campaign run feats (`CampaignSave.CarsUsed`/`Kills`) are the client's
  own claim, like the completion itself. A gamemode must report a real `RaceDuration`: zero blocks drops and times.
- **Item panel layout** — the menu holds the slots or the item grid; the details and every option (`SectionControls`
  after `MainControlCount`) are in `GarageView.InventoryPanel` beside it. The car moves over by `GarageView.PanelShift`,
  eased in `GarageCameraControls`, so a panel that changes width needs no camera change.
- **Inventory clicks** — `GarageController.ClickTile`: one click selects, a double-click wears or takes off, and Enter
  toggles (in INVENTORY both open CUSTOMIZE CAR). Pairs are matched by tile id because
  tiles are rebuilt between clicks.
- **Campaigns** (NFM1/NFM2) are `NFMWorld.Library/data/campaigns/*.txt`, parsed by `Campaigns/CampaignDefinition`
  (same directive format as stages). `CampaignLineup` ports the original `sortcars`: weighted random picks bounded
  by the furthest unlocked stage, with boss and guarantees from the stage raced. Progress is
  `data/cfg/campaign.json`. A completed run is queued and posted to `POST /campaign/complete`, which applies
  `CampaignRewards` with a per-campaign cooldown; it is unverified until anticheat exists.

- **Finishes** — per paint slot gradient, pattern and coat (shiny, flake), evaluated in `Poly.fx` from
  model-space position (`Mesh.Cosmetics`); no UVs. `FinishPattern` values are the shader's numbers: append
  only. A garage change must call `CarThumbnails.Invalidate`.
- **Outlines** — stonecold, custom colour and gradient restyle only `LineType.Flat` lines (`LineMesh`,
  `Line.fx`); a polygon's own outline style and the fix flash win.
- **Skins** — bundled cars only: `skin(Name,skins/file.rad)` in the car's .rad, relative to
  `data/models`. Each also needs a `CosmeticCatalog` item to be obtainable; the NFM 1 set (`skins/nfm1`) is the
  campaign's, one random unowned skin per rewarded completion (`CampaignRewards`). The skin file is a full copy
  of the car (keep its `w()` lines, or it is not re-centred the same way); only polygons, colours, rims and
  wheel art are used. Its own `1stColor(..)`… lines make it take paint and finishes; use the slots of the stock car's
  matching parts, because both share the player's colours. `Rad3d.CollisionRadius` keeps the stock size, and replays record the stock body (`CarSkins.Recorded`/`Dress`) so gameplay keys hold.
- **Trails and wasted effects** — `CarEffect` subclasses created by `CarTrail.Create` / `WreckEffect.Create`
  in `CarVisual.RefreshCosmetics`. `TintedFire` is the stock `Flames` recoloured.
- **Wheel swapping** — `WheelSwap.Apply` replaces only `Rad3dWheelDef.Polys` with a cached archive `Wheel`
  asset (its custom wheel mesh, else its body polygons, axle along X, outer face +X), so physics and gameplay
  keys do not move. It runs after `CarWheels.Apply`, which restores stock art; call `CarPaint.Apply` rather
  than `CarWheels.Apply` alone. `WheelPrefetch` downloads other players' wheels best-effort: they are not part
  of the race preparation handshake, and a missing wheel shows the car's own.

## Race HUD

- `nfm-world/UI/Hud/HudSkinRegistry.cs` registers Classic, World and discovered JSON skins;
  `UI/Routes/RaceHudView.cs` mounts the selected entry. Pause/settings stay outside the skin subtree.
- Settings > Game > HUD stores `hud_skin <id>` (default `classic`, from `HudSkinId.Default`); old `Classic`/`World`
  values migrate. Missing skins fall back without losing the saved ID.
- World (`nfm-world/UI/Hud/WorldSkin/`) is the logo's lettering and stage signboards (`SignPalette`, `Signs`): place, lap
  and standings top-left, arrow top-centre, power and damage top-right, radar bottom-left, speed bottom-right. Each is a
  `WorldGadget` that paints itself on a `Canvas`; `WorldHud` only lists them. `hud_world_meters` (`bars`/`radial`) moves
  power and damage around the radar. The standings fill the left edge, so World places the chat, the ghost list, the voice
  list and `TopLeft` gamemode widgets elsewhere. It draws its own radar, so `RaceOverlays` skips the shared one.
- **Gadget skins** (`nfm-world/UI/Hud/GadgetSkin/`) are a port of phy-angled-physics's DS-addons HUD pack: `dsmod2`,
  `blackfusion`, `digital7`, `s7`, each a whole-set replacement drawn in phy's 800×450 frame (speedometer, position,
  damage/power, guidance arrow, opponent list, radar, chronometer, track visor). `GadgetHud` applies the safe zone and
  `HudScale` and maps every helper from phy coordinates to screen, so a port reads like the original. All seven
  gadgets per skin are immediate-mode `RenderContent` draws through the nanovg-style `IGraphics` path API (`Arc`,
  `BezierTo`, `Ellipse`, polygons, rounded rects) — vector-crisp at any resolution, no sprite art. `GadgetRadar` shares
  the rotating map and blips. They draw their own radar and opponent list, so `HudSkinRegistry.DrawsRadar` keeps the
  shared `RaceOverlays` radar out of the way. `digital7`/`s7`/`dsmod2` use the `Digital7`/`Yukari` fonts phy shipped
  (`data/fonts/`, baked to `.msdf` by the build). The gadget-only data (`SpeedFraction`, `TopSpeed`, `LapSplits`,
  `ArrowDistanceMeters`, `MusicTrack`) rides `IHudData`, filled by `RacePhase.UpdateHudPresentation` from its own race
  clock; no gamemode tracks it.

  Porting rules — each of these silently produces a mirrored or shifted HUD:

  |Rule|Why|
  |---|---|
  |**Angles**: Java2D `fillArc`/`drawArc` measure y-up (0° at 3 o'clock, positive counter-clockwise); `G.Arc` is y-down. Emit the wedge as a polyline with Java's own `cx + r·cos θ, cy − r·sin θ` rather than converting angles — `G.Arc`'s large-arc/sweep flags disagree with Java2D past a half turn|A straight conversion mirrors every dial|
  |**Text**: phy's `drawString` anchors at the baseline; `IGraphics.DrawString` anchors at the line-box top. Add `metrics.LineHeight − metrics.Ascent` (the `IFontMetrics.Ascent` member exists for this)|Labels sit a descent high otherwise|
  |**Fonts**: phy lays out against Arial. `NotoSans` is the closest shipped metric; `DroidSans` is visibly wider and shifts centred/right-aligned text|Jitter in every label|
  |**`List<T>` does not implement `IReadOnlyList<T>`**|`RaceState.LapSplits` needed an explicit `IHudData.LapSplits => LapSplits`, or the interface's empty default won and the chronometer never drew|
  |**Overlapping translucent shapes**: Java2D `Area` unions (`BF_pow`, dial pie + closing polygon + skirt) must be one outline, or every overlap blends twice|Build a `ShapeRegion` (LibTessDotNet, positive winding, boundary contours) once and draw it with `FillRegion`/`StrokeRegion`. Flatten arcs at 8° and offset ellipse vertices half a step off the axes; finer steps and axis-aligned vertices leave hairline gaps in the fill|
  |**Pixel-exact art**: Apos grows every shape by its AA band and rounds caps/joins, so a 1px phy line renders ~1.5px|`GadgetHud` brackets drawing with `G.SetExactCoverage(true)`: centred AA at `aaSize` 1, square caps, mitre joins (Java2D's default stroke). Nothing else should enable it|
  |**Gauge points**: phy's `px − (int)(sin·r)` truncates toward zero, and its `sin`/`cos` tables are doubles rounded to float|Use `GadgetHud.Gauge`, not `Polar`; a float `MathF.Cos(120°)` truncates a pixel the other way. Needle angles are `(int)` too|
  |**Speed units**: S7's needle is `120 − (int)(|speed|·2/3)` in raw speed, not a fraction of top speed|`IHudData.TopSpeed` carries the stat; the labels run `0` at −120° to `360` at +120°, coloured by whether the needle has passed them|
  |**Anchoring**: phy drew on a fixed 800×450 canvas; a plain origin at the safe zone's top-left makes the right-hand and bottom gadgets float off their edges as `hud_scale` changes|`Anchor(HudAnchor.Top/TopRight/BottomLeft/BottomRight)` before each gadget group: the anchor point of the 800×450 frame is pinned to that edge of the safe zone, so the gauge grows away from the edge it belongs to. Left/top stay top-left|
  |**Thin rings**: a *filled* annulus one or two phy units thick loses chunks to the fill solver and its outer edge tears|Stroke it at the band's mid radius with its exact width. S7's r80..82 and r82..83 rings both are|
  |**Angle conventions differ**: phy's gadget trig puts 0° at the *top* (`px − sin θ·r, py − cos θ·r`); `IGraphics.Arc`/`ArcStroke` put 0° at 3 o'clock and sweep y-down|An arc ported from phy needs its start reduced by 90° (`-120, 240` becomes `-30, 240`). Getting this wrong draws the arc over the opposite half of the dial|
  |**Java2D arc width is a diameter**: `fillRoundRect`/`RoundRectangle2D` take the corner arc's *diameter*, so passing phy's number straight through cuts every corner twice as deep|Halve it when building a `ShapeRegion.RoundRect`. `BF_pow` passes 15 and needs 7.5; at 15 the panel's cut corner drops below the half disc beside it, leaving that disc's rim standing proud as a bump|
  |**Concentric dial parts**: phy's DSmod2 ticks and needle sit at (750,400) while the arc that outlines the dial is drawn about (746,395) at radius 75|Draw both from the arc's centre, with every tick's outer end exactly on its radius. phy's own ticks overrun the rim on one side and stop short of it on the other|
  |**Do not copy phy's truncation into curved contours**: it applied `(int)` to tick endpoints and ring-band points, which makes a 1px band wander in thickness|`Gauge` is for ticks/needles only. Ring bands use continuous `Polar` points, and a band under a pixel wide is stroked, not filled|

  The ground truth is phy's own painters rendered headlessly: `scratch/gadget-ref/` (gitignored) compiles the
  decompiled `GadgetPainter.java`/`Chronometer.java` against small stubs and writes `png/ref-<variant>-{dark,bright}.png`
  at 800×450. Build it with any JDK 17 (`javac -d out src/com/radicalplay/nfmm/*.java`, then
  `java -cp out com.radicalplay.nfmm.RefMain <1..4> <out.png> <phy-font-dir> [dark|light][solo][scale]`). Capture the
  NFMW side at the same size with `NFMWorld/UiHarness/race-hud-800-*.json` (or `race-hud-<skin>.json` for 1280×720,
  which is the same frame at the game's HUD scale). `race-hud-wide.json` (1920×720) and `race-hud-tall.json` (800×1000)
  are the anchoring fixtures: right-hand and bottom gadgets must stay on their edges in both — after the fixes above
  every gadget matches phy within ~2 px at the reference size.
  `IGraphics.SaveState`/`RestoreState` carry the **stroke width and the coverage mode**, not just the
  clip: a HUD that sets a 3px outline inside a save/restore must not leave every later node drawing 3px
  outlines. `GadgetHud` and `ClassicHud` both rely on that.

  "Now listening" is an **announcement**, not a state label. `RacePhase` reads `GameSparker.CurrentMusic`
  and fills `hud.MusicTrack` only for a few seconds after a track starts or is replaced, and leaves it
  null when nothing plays. Deriving it from the stage's configured soundtrack kept the visor on screen
  for the whole race, and on screen even with music off.

- `hud_scale` is a 0.5–2 user multiplier (`HudScaleSettings`, default 1), live in the HUD preview; Classic adds a
  1.15 default multiplier (`HudScaleSettings.ClassicDefault`). `HudScaleHost` isolates the skin's scale from menu UI.
- `hud_safezone_x`/`hud_safezone_y` keep 0.8–1 of each viewport axis (default 1). Skins inset anchors symmetrically via
  `HudSafeZoneSettings`, without reducing scale. Settings/preview controls stay outside the safe area; the preview
  shows a boundary guide.
- Keep `HudScaleHost` absolutely positioned: countdown/finish overlays must not consume flex space beside the HUD.
  TT position compares the player with its recorded ghost; ghost checkpoint progress updates during playback, while
  arrow targeting still excludes fake players.
- Skins consume `NFMWorld.Library/Hud/IHudData.cs`; `RacePhase.UpdateHudPresentation` copies standings/targets without
  retaining plugin objects. Keep telemetry/target logic in the host.
- **Standings order** is the server's, not the grid's. `PvpServerGamemode.CompleteRace` sorts into three keys: finishers
  and still-running cars by position, then DNFs newest death first. A car's wasted flag is relayed by its owner in
  `CarFrame.TheBitFlags.Wasted` and exposed to gamemodes as `IServerGamemodeContext.IsPlayerWasted`; `TrackWasted`
  stamps the tick each death is first seen. Reviving through a fix hoop clears the stamp, so a revived car is live
  again and can still win. A forfeit stamps the same field, so a leaver sorts with the dead.
- **Race constraint** — the PvP `constraint` config option (`racing` / `wasting` / `both`, default both) is parsed
  into `RaceConstraint` (library, `[PluginVisible]`). It gates the finish: `PvpGamemode.Finish` only fires on the
  first car across the line when `Racing`, and `PvpServerGamemode.CheckConstraint` ends the race when at most one car
  is alive when `Wasting`. "Alive" is the current relayed state (`WastedAt < 0`), not a latched first death, so a car
  revived through a fix hoop still counts. A solo session never satisfies the wasting rule.
- **Watching a race you are not in** — `C2S_SpectateSession` (lobby → `S2C_RaceStarted` with
  `Spectator = true`). The GM hands out one spectator token per race
  (`Lobby2RaceServer_CreateRaceResponse.SpectatorToken`); a connection using it joins `session.Clients`
  but never `LoadedCount`, so it receives every `S2C_PlayerState` (relayed to all clients) without
  affecting the race start or the gamemode's players. The timestamped `_sessionMatches` map in
  `GameOrchestrator` is what lets the lobby find a running race to hand over; it is cleared when the
  GM reports the result. On the client the roster has **no** `ClientPlayer` (which is why
  `IGamemode.ClientPlayer` is nullable and `BaseClientGamemode.FirstClientPlayer` replaced `Single`);
  `RacePhase` then rides `SpectateCar()` — the lock-key target, or the leader — and skips `Forfeit` on quit.
  It relays no `PlayerState` at all (`_spectating` guards the bot loop, or an ownerless bot would look like one
  it fielded), and it is neither winner nor loser: `PvpGamemode.Finish` leaves `ClientWon`/`ClientLost` false when
  `ClientPlayer` is null, so a watched race does not end on `YOU LOST!`.
- A **wasted** client is spectated: `RacePhase.GameTick` passes `TargetCarFor(car)` to the camera instead of the
  client car. The lock keys pick the target (same `LockTargetHelper.LockedCar` the arrow uses, which refuses a
  wasted car), falling back to the nearest live opponent. `IHudData.Spectating` carries this to the skins, which draw
  only the name (the arrow has no heading to point from). A revive clears `Wasted`, so the camera returns by itself.
- The race ends when **any** car's `CurrentLap` reaches `Nlaps` (`PvpGamemode.Finish(winner)`), not only the
  client. `HudState.StateText` carries `"<name> finished first, race over!"` / `"You finished first, nice job!"`,
  and `HudState.Finished` / `ClientWon` / `ClientLost` are copied to `UiState.Race`; `RaceHudView` draws
  `YOU WON!` / `YOU LOST!` in the Adventure font at the top **only for the classic skin**. It uses
  `GlassCardUi.CenterText`'s optional top/height band and font, which centres it the same way as the small message
  (the default row/flex centring did not centre horizontally).
- Race status text is `RaceAnnouncer` (`NFMWorld.Library/Hud/`), ticked from
  `BaseClientGamemode.UpdateHudAndSounds`: it diffs car/opponent state and posts into two timed slots
  (`StatusMessage`, `StuntMessage` on `HudStateData`). Durations are **seconds** and converted with `SecondsToTicks`;
  phy's counters were 21.4 tps, so copying a tick number fires a third as late at 63 tps. `nfm-world/UI/Hud/RaceMessages.cs`
  draws both lines outside the skin; blinking is gated on `SettingsMenu.HudFlash` (`hud_flash`, default on) along with
  the Classic damage-bar blink. Kill credit reads `CarPhysics.LastDamageFrom`, written by `Regx`/`Regy`/`Regz` when
  they actually deal damage. Missed-checkpoint detection lives in the announcer (`CheckpointNear` / `CheckpointFar`,
  ground contact required), not in the physics step where phy kept it.
- Custom skins live in `data/hud/skins/<id>/skin.json`. Schema/discovery/tests: `NFMWorld.Library/Hud/`,
  `NFMWorld.Library.Test/HudSkinTests.cs`; sample: `nfm-world/data/hud/skins/minimal/`. Discovery happens once
  (`HudSkinCatalog.Discover`), never per frame.
- Classic (`nfm-world/UI/Components/ClassicHud.cs`) uses the generated `data/images/power.hud.svg` and
  `damage.hud.svg`; editable sources remain `power.svg`/`damage.svg`. It loads them through `IGraphics.LoadSvgImage`
  with stage snap and the original `loadsnap` channel cap (225); text/outline colors also receive snap.
  `SvgColorAdjustment` adjusts generated hex paints, `fill`/`stroke`/`stop-color`/`color` attributes, and gradient
  stops.

---

## Graphics & audio

- **Backends** — `IGraphicsDevice`/`ICommandBuffer` in `NFMWorld.Graphics.Abstraction`; implementations
  `NFMWorld.Graphics.OpenGL` (ANGLE GLES), `NFMWorld.Graphics.DesktopGL` (desktop core profile),
  `NFMWorld.Graphics.D3D11`, `NFMWorld.Graphics.WebGPU`, and `NFMWorld.Platform.WebGL` for the browser. Selection is a
  `switch` on `Renderer` in `WorldGame`'s constructor (`Renderer.Angle` / `D3d11` / `DesktopGl` / `WebGpu`), and the
  default branch picks **D3D11 on Windows** and **ANGLE everywhere else**. The browser head picks
  `Renderer.WebGpu` or `Renderer.Angle` from `SettingsMenu.BrowserRenderer` instead, and hands it a
  `WgpuNativeContext` or a `WebGlContext`. Each desktop backend has a `.Smoke` project that runs it headless. The
  ANGLE arm is `#if ANGLE`, which the game and backend projects define.
- **D3D11 compiles shaders at launch**, so `D3D11ShaderCache` keeps the DXBC under `data/cfg/shadercache` beside the
  binary, keyed by a hash of the HLSL + profile + compiler version. A cold cache is ~1.8 s of the first frame (the
  shape shader's pixel stage is most of it) and the boot message covers it; a warm one is ~0.1 s. Reads check the
  install directory and then `<LocalApplicationData>/NFMWorld/cache/shadercache`, and writes go to whichever can be
  written, because an install under Program Files would otherwise recompile every launch.
- **D3D11 submission** — constant buffers and their CPU blocks are retained by aligned block size;
  reflection computes that size once per pipeline. Same-pointer texture/sampler binds retain their
  existing COM references, but draws still bind resources to recover from render-target hazards.
  `dotnet run --project NFMWorld.Graphics.D3D11.Smoke -c Release -- --benchmark` compares mapped writes with `UpdateSubresource`;
  mapping showed no consistent win, so production keeps `UpdateSubresource`.
- **Instance-buffer retention** — `RenderQueue.Clear()` starts a frame; `Clear(beginFrame: false)`
  clears another pass without aging the cache. `Scene` marks the frame once before shadow/main
  passes. Buffers grow geometrically, draw/upload only the active count, and expire after two
  complete unused frames. Temporary queues must be disposed after flushing.
- **Two uniform blocks** — loose uniforms are the draw block (`_Global`, b0), uploaded for every draw.
  `cbuffer PassUniforms : register(b1)` keeps its values across draws and pipelines and is uploaded only when
  written. Poly.fx and Line.fx share the one in `MeshPass.fxh`; `MeshPass.Write` fills it once per
  `RenderQueue.Flush`, so a value goes there only if nothing drawn inside a flush needs another one (sparks use
  another outline mode, so those masks are per draw). A uniform's slot is `UniformParam.Slot`, not its offset.
  Code drawing with these pipelines outside a flush calls `MeshPass.Write` itself. Draw counts and timings:
  `.facts/mesh-draw-counts-and-pass-uniforms.md`.
- **Ground and sky shade each pixel once** — `SortKey.CompareGroundLast` orders every stage: terrain/opaque ground
  (`Ground`), clouds, mountains, solid road/car faces, ground polys (then the flat plane), sky, and only then outlines,
  translucent faces and transparent water. Terrain draws first because it writes depth: buried faces fail depth and
  never mark stencil. The sky and its stars test stencil bit 0 (cleared by opaque terrain, faces, clouds, mountains,
  ground polys and opaque water); transparent water draws after the sky and does not clear it, so it blends over sky.
  Ground polys test bit 2 (`GroundPolyOpen`, cleared by solid faces and by the first ground poly to pass), draw top
  layer first and skip faces and lower layers. `Scene.Render` clears stencil to 255; car faces also clear bit 1. Dust,
  skids and fix flares test bit 1 to retain their behind-car ordering. Because `Sky.Render` no longer clears the
  target, `Scene.Render` clears to `Sky.BackgroundColor` when a `ClientStageRenderer` has a sky. Draw a stage only into
  a target with stencil. `GroundFlat.fx` and `GroundDrape.fx` (plain sculpted ground polys) must stay free of
  `clip()`, or the GPU cannot reject covered pixels before shading them; other draped/painted/water modes still use
  `Ground.fx`. `GroundChunks` culls ground polys by view and by the Render Distance setting (never by fog), for flat
  stages and for draped sculpted ones (`EnvironmentMeshData.LayerSplitTriangles`).
  WebGPU ignores `ReferenceStencil`, so stencil tests there have to compare with 0.
- **GL compiles the shape shader on every cold cache, and that is the whole cost of a first launch.**
  `GlProgramCache` (`NFMWorld.Graphics.OpenGL`) writes linked programs through `OES_get_program_binary` and reloads
  them in ~1 ms; the apos-shapes boot variant is 3.3 s cold and a dash variant 64–127 s. Desktop needs the cache
  because the bundled ANGLE has none. Chromium has its own, keyed by source text and surviving restarts, but exposes
  no `program_binary` extension, so the browser build can only benefit from it: a first launch (new install, GPU
  driver update, cleared profile, changed shader text) pays the full link and the dash variants trip the ~100 s GPU
  watchdog, while later launches are 1–5 ms. **Never measure browser link cost on fixed source text** — append a
  nonce and pair it with a warm run, or the number is Chromium's cache. See
  `.facts/browser-shader-link-blows-the-gpu-watchdog.md`.
- **WebGPU** — wgpu-native **v29** on the desktop, Dawn's **`emdawnwebgpu`** in the browser, both through
  **`Maxine.Silk.WebGPU`** (the `Maxine.Silk.WebGPU/` submodule). Opt-in on the desktop (`--backend=webgpu`, or the
  "WebGPU" video setting) on Windows, macOS and Linux; **the browser defaults to it whenever the page can hand over a
  device**, with WebGL2 as the other entry in the same renderer list. Shaders are the bundles' WGSL, translated at
  build time from the same SPIR-V the other backends cross-compile (Taint, see the shader pipeline below). On desktop
  shader cost it wins
  only on a cold cache: an RTX 4070 SUPER builds its boot/dash/all-features pipelines in 107/426/819 ms against
  2.9 s / 64 s / 127 s of ANGLE link, but warm both are single-digit ms and `requestAdapter`+`requestDevice`
  (71–167 ms) makes it the slower option; in the browser the link time it saves is what the WebGL2 path spends
  against a ~100 s GPU watchdog (see `.facts/browser-shader-link-blows-the-gpu-watchdog.md`).

  **The window is the caller's to describe.** `WebGpuDeviceDescription` takes a `WebGpuWindow`
  (`WebGpuWindowKind` + handle + optional display/`CAMetalLayer`), and the backend picks the matching
  `Wg.SurfaceSource*`: `SurfaceSourceWindowsHwnd`, `SurfaceSourceXlibWindow` (display **and** window number),
  `SurfaceSourceWaylandSurface` (display and surface), `SurfaceSourceMetalLayer`. Nothing in
  `NFMWorld.Graphics.WebGPU` references SDL, and `NFMWorld.Platform.SDL3` knows no
  graphics API: `SdlWindow.NativeHandles` (`NativeWindowHandles`, system + window + display + layer) answers from SDL's
  own window properties, and `WorldGame.ToWebGpuWindow` is the single translation point. A `Kind` of `None` means
  offscreen, which is what the smoke harness and the browser use.

  |Gotcha|Rule|
  |---|---|
  |The Metal view is SDL's|`SDL_Metal_CreateView` adds a subview SDL owns and clears `SDL_WINDOW_OPENGL`/`SDL_WINDOW_VULKAN` on the window, so `SdlWindow` creates it lazily — on the first `NativeHandles` read, never at window creation, where the GL arms share the class — and destroys it before `SDL_DestroyWindow`|
  |`PlatformTarget` follows the RID|wgpu-native ships arm64 for Linux and macOS as well as Windows, so the backend's pin is `arm64` when `$(RuntimeIdentifier)` names arm64 and `x64` otherwise (a fixed `x64` is NETSDK1032 for `-r osx-arm64`). The pinned projects' assemblies stay IL-only, so the machine field does not gate loading either way|
  |The native copy falls back to the build host|`WgpuNativeLayout` (in the submodule) and `AngleNativeLayout` resolve `$(WgpuNativeRid)`/`$(AngleNativeRid)` → `$(RuntimeIdentifier)` → `$(NETCoreSdkRuntimeIdentifier)`, but a head build leaves only the last: the SDK strips `RuntimeIdentifier` from the invocation that collects a referenced project's copy-to-output items (`GetCopyToPublishDirectoryItems` depends on it too), and `AdditionalProperties` is honoured only by the reference's *build* pass. So `dotnet publish NFMWorld -r linux-x64` on Windows produces `libEGL.dll`/`libGLESv2.dll`/`vulkan-1.dll` and no `.so` at all — a cross-RID publish from a foreign host is not a runnable artifact. `desktop_release.py build` passes `-p:WgpuNativeRid=<rid> -p:AngleNativeRid=<rid>` and, for macOS, overwrites the published `libwgpu_native.dylib` from the submodule's `runtimes/<rid>/native` copy: the native layout target also sees a host-fallback pass, and on a macOS host both passes write the same `libwgpu_native.dylib` name, so without the overwrite an arm64 build on an Intel runner carries Intel bytes. `release.yml` publishes Windows and Linux on their own OS runners; the single macOS `macos-15-intel` job builds `osx-arm64` and `osx-x64` in parallel from two checkout copies, relying on Xcode's x64/arm64 toolchains and NativeAOT's same-OS cross-architecture support|

  **The bindings are ours.** `Silk.NET.WebGPU` 2.23.0 is gone: its structs predate `WGPUStringView` labels (which
  shift every descriptor by 8 bytes) and its native package ships 250 exports against the header's 206 declared
  functions — **47 missing**. `Maxine.Silk.WebGPU` is generated from a pinned `webgpu.h`/`wgpu.h`/`dawn-webgpu.h` with
  the same `tools/SilkGenerate` passthrough `Maxine.Silk.EGL` uses, and ships wgpu-native v29.0.1.1 binaries beside it
  (228 exports, nothing missing). Regenerate with `dotnet run --project tools/SilkGenerate -- generator.json`; it is
  a no-op against the committed output.

  |Gotcha|Rule|
  |---|---|
  |Namespace has no `Silk` segment|generated code names `Silk.NET.Core.Bool32` in full, and a namespace containing `Silk` shadows it (CS0234). Package ids keep `Maxine.Silk.`, the C# namespace is `Maxine.WebGPU`|
  |Flag sets are `typedef WGPUFlags`|`webgpu.h` declares them `typedef uint64_t WGPUFlags WGPUBufferUsage;` with the bits as `static const`, so the typemap keys are the header's **real typedef names** (`WGPUBufferUsage`, not `WGPUBufferUsageFlags`) and the hand-written enums are `: ulong` — a narrower enum shifts every struct carrying one|
  |Regeneration needs four things|`libclang.dll`+`libClangSharp.dll` beside the generator host, an existing `output.licenseFile`, `bakery.profileNames` naming the header's base name, and `silk_touch_sealed_vtable_creation = true` in `.editorconfig` (without it SilkTouch emits 0 of 572 bodies)|
  |Dawn's duplicate `SType`/`FeatureName` tokens|the bakery adds core enums first and keeps the first token by name, so Dawn's copies never land. They live in the hand-written `src/Extensions/…Dawn/DawnSType.cs`, which regeneration leaves alone|
  |wgpu-native stubs **abort the process**|`wgpuInstanceWaitAny`, `wgpuGetInstanceFeatures`, `wgpuHasInstanceFeature` and the `TimedWaitAny` instance feature are all `panic!` stubs in v29. Requesting the feature makes `wgpuCreateInstance` panic; asking whether it exists panics too. So all async uses `CallbackMode.AllowProcessEvents` driven by `wgpuInstanceProcessEvents` (the callback then runs on the waiting thread, so captured locals need no lock), and the instance asks for nothing. `Maxine.WebGPU.Extensions.WGPU` is referenced only for `DevicePoll`|
  |A 2D colour attachment must declare no depth slice|`RenderPassColorAttachment.DepthSlice` 0 is *slice 0*, not "none" — submit fails with "Depth slice was provided but the color attachment's view is not 3D". Use `WebGPU.DepthSliceUndefined`|
  |`TextureViewDescriptor.Usage`|new field; the surface view needs `TextureUsage.RenderAttachment`|
  |`SurfaceGetCurrentTextureStatus`|`SuccessOptimal` and `SuccessSuboptimal` both draw; `Timeout`/`Error` leave the texture's ownership with wgpu (never release it); only `Outdated`/`Lost` are released and reconfigured|
  |Surface format|`SurfaceGetPreferredFormat` is gone. `WebGpuSwapchain.PickSurfaceFormat` walks `SurfaceCapabilities.Formats` (Bgra8 → Rgba8 → first → fallback) and frees the capabilities; the boot log and `Configure` share it so they cannot disagree|

  The browser arm is `NFMWorld.Platform.WebGPU` (`net12.0` — the workload gates its Emscripten packs on
  `TargetFrameworkVersion >= 12.0`) plus the same backend compiled with `_ext` widened to `Wgpu?`. `WgpuNativeContext`
  emits the 64 entry points the backend calls through `nfmw_*` C forwarders and `[UnmanagedCallersOnly]`
  trampolines; `native/build_wgpu.py` builds Dawn's `emdawnwebgpu` port against the workload toolchain and links its
  archive into the module. What differs from the desktop:

  |Fact|Rule|
  |---|---|
  |The page creates the **device**, not the module|adapter/device requests answer through promises, and a `.then` microtask never runs inside a synchronous boot (measured: `wgpuInstanceProcessEvents` spun 6.6M times, never fired). `main.js` does `requestAdapter`+`requestDevice` *before* `dotnet.create()` and parks the device on `Module['preinitializedWebGPUDevice']`; `emscripten_webgpu_get_device()` imports it with no future. `WgpuNativeContext.AcquireDevice()` is that call|
  |There is no adapter|`emscripten_webgpu_import_adapter` is declared but implemented nowhere, so `Adapter` stays null and every adapter query goes to its device-level equivalent (`DeviceGetAdapterInfo`/`GetLimits`/`HasFeature`). `SurfaceGetCapabilities` ignores its adapter argument here, so a null is fine|
  |No uncaptured-error callback, no `DevicePoll`, no `SurfacePresent`|`emdawnwebgpu` exports none of the three. `Present` releases the view and texture and stops (the canvas is composited when the rAF callback returns); `Poll` is a no-op; `ReadTexture` throws|
  |WGSL is per-target|naga rejects `diagnostic(off, derivative_uniformity)`, Tint requires it. `IShaderModule.WgslBrowser` is a second member, emitted only when a browser flavour exists|
  |The canvas holds one context type|`getContext('webgl2')` locks WebGPU out of the canvas for good, so `main.js` defines `__nfmwGlExtensions` as a lazy function and only the GL branch calls `WebGlContext.Create()`|
  |`BrowserWebGpuAvailable` gates the renderer list|`SettingsMenu.Renderers` is a property (not a field) so the page's answer, arriving before `Main` but after type initialisation could have run, still shapes it: `WebGPU`/`OpenGL ES` or `OpenGL ES` alone. `BrowserRenderer` maps the name back to `Renderer.WebGpu`/`Renderer.Angle`|
  |JS libraries need forward-slash paths|`--js-library=` on a wrapper path with backslashes reaches node, whose `readFileSync` drops them (`W:projectsNFM-World…`). The csproj rewrites them with `System.String.Copy(...).Replace('\','/')`, and port order matters: `enum_tables`, `generated_struct_info`, `generated_sig_info`, `library_webgpu`|
  |`--use-port=emdawnwebgpu.port.py` is a trap|its `linker_setup` requires `LINK_AS_CXX`, which errors under the SDK's `emcc`; drive `native/build_wgpu.py` (its own `EM_CACHE`, `EMSDK_PYTHON`, `DEFAULT_TO_CXX`) instead|
  |`Pfn*Callback.From(d)` builds a callable through `SilkMarshal.DelegateToPtr`|a delegate-derived code address is not callable back from native code on wasm — only a `[UnmanagedCallersOnly]` one is (see `.facts/wasm-pinvoke-table-and-gl-proc-addresses.md`). The browser arm sidesteps it by not using a callback at all: no adapter or device request, no uncaptured-error callback, and `ReadTexture` throws, so all four `.From` sites in `WebGpuGraphicsDevice.cs` are desktop-only. The trampolines in `WgpuNativeContext` are the other half — `[UnmanagedCallersOnly]` bodies for the entry points `calli` takes addresses of|

  Traps worth keeping in mind when touching it:

  |Trap|Rule|
  |---|---|
  |`surfaceTexture` is one frame|`BeginFrame` acquires it on the first pass that draws into the surface and `Present` releases the view, presents, and only then releases the texture. Releasing the texture first **discards** the frame — wgpu-native's texture destructor discards any acquisition whose surface has not presented yet — so `wgpuSurfacePresent` then fails with "Surface image is already acquired" (it means the slot is empty, not that it is occupied). The host presents (`WorldGame` submits, then presents); presenting inside `Submit` acquires the surface twice, and presenting a frame that never opened a surface pass is an error, so `Present` is a no-op unless a frame was acquired|
  |`destroy` is not a refcount drop|wgpu invalidates a destroyed texture/buffer for every submission made *after* the destroy, and the whole frame is one command buffer submitted at the end. Apos' glyph atlas and `ImmediateBatch3D` legitimately replace and dispose their old texture/buffer mid-frame, so `WebGpuGraphicsDevice.DeferDestroy` queues the destroy until just after the next submit. Without it the process panics inside Rust with `Texture Id(...) is destroyed`|
  |A pass resolves its ids when it ends|`wgpuRenderPassEncoderEnd` runs `run_render_pass`, which looks up every bind group, attachment view and pipeline the pass recorded. Releasing one of those while the pass is still open panics on a vacant storage slot ("Id(...) does not exist"), and the abort is inside the native library, so nothing in .NET sees it. A variant rebind mid-frame (the uniform ring growing, the glyph atlas changing the texture) releases the group the open pass already recorded, which is why those releases go through `DeferDestroy` too, not just destroys. The smoke's `REBIND`/`RING` checks are that regression, and reverting the deferral reproduces the panic|
  |Pipelines bake attachments|colour/depth format and sample count are part of the pipeline, so `WebGpuPipelineState` builds a variant per (colour format, depth format, samples, filterability) - `Poly` alone draws into both the swapchain and a single-sample shadow cascade|
  |Uniform and staging writes|`queue.writeBuffer` is ordered only against submits, so two writes to one block with a draw between them would collapse; per-draw uniforms go through a dynamic-offset ring and `UpdateBuffer` records a `copyBufferToBuffer` from a staged chunk, both inside the recording|
  |Copies move whole words|every queue write and buffer copy is in 4-byte units, so a buffer whose logical size is not a multiple of 4 — an index buffer of an odd number of 16-bit indices, 870 bytes — allocates `WebGpuBuffer.GpuSize` rounded up and pads the copy length. An unaligned size is not clamped: wgpu rejects the copy, the update is silently lost, and the only trace is the uncaptured-error callback (`CheckUnalignedCopies` covers it)|
  |Validation failures are invisible otherwise|wgpu logs them to stderr and carries on, so the device's `UncapturedErrorCallbackInfo` (installed by `DeviceDescriptor`, since `wgpuDeviceSetUncapturedErrorCallback` no longer exists) is the only way the game sees one; `ReportError` reports each distinct message to `GraphicsDiagnostics.Warning` (once per device, capped). That is how the copy bug above was found: 2,649 validation errors in one boot — a queue write and a recorded copy per update — while every frame kept rendering|
  |A texture copy's offset is aligned to the *format*, not to 4|`validate_texture_buffer_copy` checks the buffer offset against the destination's `block_copy_size`, so a 4-byte-aligned staging region is wrong for anything wider: an `Rgba32f` upload (16 bytes per texel — the Apos glyph and MSDF atlases) at offset 4 is refused. The staging ring only guarantees 4, and its cursor moves by whatever the frame's buffer updates left, which is why it broke only once a collision's sparks shifted the next atlas upload into one of the three-in-four bad positions. `WebGpuDynamicBuffer.Allocate(size, alignment)` takes the stricter alignment and `UpdateTexture` passes `Format.TexelBlockBytes()`. On this desktop's `wgpu_native` the misaligned copy **aborts the process** inside `wgpuQueueSubmit`; on the browser it is the reported uncaptured error plus the freeze/black flash (`CheckTextureUploadAlignment` covers it)|
- **Polygon brightness** — `PolygonShade` in `Mad.fxh` (Poly.fx and Line.fx) is NFMM's own `projf / deltaf + 0.3`:
  the first triangle's edge lengths seen from above over their real lengths, not `dot(n, L)`. Outlined models clamp it
  to 0.6–1; `stonecold` ones multiply by 0.86/0.89, bottom out at 0.37 and honour the fixed `gr(...)` brightnesses.
  `PolyShading` (`Mad/Rad/PolyShade.cs`) encodes the edges and kind per vertex. `Rad3dPoly.Shade` is deliberately not
  serialized (it would change every stock package hash); packaged models infer it from their outlines. Code that cuts a
  polygon must carry `Shade` and `ShadeEdges`, or the pieces shade differently from their neighbours. Snap comes before
  the shade, because it clamps.
- **Text/fonts** — `FontStashSharp` with pre-baked MSDF atlases. `NFMWorld.MsdfCache.targets` bakes
  `data/fonts/*.msdf` at build time (the game loads that file instead of baking ~220 glyphs at startup); adding a font
  means adding it under `data/fonts/`. The baker is built by a **nested** `MSBuild` call that passes
  `BuildProjectReferences=false`: its properties (`RuntimeIdentifier=`, `PublishReadyToRun=false`) are global, so
  letting them reach the tool's references builds a second instance of Apos.Shapes and its chain into the same
  `obj/Release/net11.0` the surrounding build is writing, and the loser fails with `CS2012 ... dll for writing`
  (the wasm publish died on exactly that). Builds only the tool, so the bake hooks `BeforeTargets="CoreCompile"` -
  the references exist after `ResolveReferences`. Any other nested build must keep its projects disjoint from the
  outer graph, or strip the leaking properties.
- **HUD upload paths** — radar terrain uses `RadarPolygons`' triangle batch, and `AposGraphics.FillOval`
  uses analytic ellipses rather than transient baked paths. Glyph-atlas uploads borrow the arena span
  during a live frame; only deferred uploads own a copy. `NFMWorld/UiHarness/race-hud-radar.json` sets
  `preview: false` to exercise the actual radar overlay rather than the preview-only HUD.
- **Audio** — FAudio (`NFMWorld.Audio.FAudio`) plus NAudio/LibOpenMPT for tracker formats, behind
  `NFMWorld.DriverInterface`. There is no BASS path.
  Source-voice fades share an engine-owned timer with a monotonic 100 ms envelope; never spin or
  create one task per fade. Engine disposal drains pending voice destruction and PCM-release callbacks
  before releasing the native device; callbacks may reenter disposal.

## Shader Pipeline (HLSL → SPIR-V → C#)

Shaders live in `data/shaders/*.fx` with `*.fxh` headers (`Mad.fxh` is included by four shaders). At build,
`NFMWorld.ShaderCompiler.Task` — imported via `NFMWorld.ShaderCompiler.Task/NFMWorld.ShaderCompiler.targets` — runs
before `CoreCompile` and:

1. compiles HLSL with **shaderc** (`Silk.NET.Shaderc`), targeting Vulkan 1.1 SPIR-V,
2. reflects and cross-compiles with **spirv-cross** (`Silk.NET.SPIRV.Cross`) to the per-backend sources (HLSL for
   D3D11, GLSL for GL), and runs the same SPIR-V through **Taint** to WGSL for WebGPU, in-process through
   `TaintSharp` (bindings to a packaged Dawn Tint built with its SPIR-V reader),
3. emits **one C# bundle class per technique** under `obj/…/ShaderCompiler/`, and `IncludeShaders` globs those into
   the compile.

WGSL is optional per build: `WgslCompiler.Available` is false where no `taint` native can be loaded — `osx-x64` has
no managed binding, the native is looked up beside the task assembly, then `AppContext.BaseDirectory`, then
`NFMW_TAINT`, then `PATH` — and the bundles then carry empty
`Wgsl`/`WgslBrowser` strings. `WgslCompiler.UnavailableReason` carries the reason the build log prints. WGSL feeds the
WebGPU backend on both the desktop (wgpu-native) and the browser (Dawn). It is emitted as **two flavours** — see the
`diagnostic` row below; `WebGpuResources.WgslFor` picks by `IsBrowser`.

**taint runs in a child process, never in the build's own** (`WgslTranslator.cs`). Native code fails by aborting the
process it lives in, and an abort inside the `TaskHostFactory` node is `MSB4217 "Task host node exited prematurely"`
with no library named and no managed code on the way out — which is exactly how macOS failed while the same dylib
loaded and translated on Windows and Linux. So `NFMWorld.ShaderCompiler.dll --wgsl-server` is the translator (one
length-prefixed request/reply per stdin/stdout frame, `WgslTranslatorServer`), and `WgslCompiler` only ever talks to it
over pipes. A dead child costs the tree its WGSL and prints its exit status plus stderr — the only place a native abort
says anything — instead of failing the build; a module that cannot be translated still fails it (`StatusFailed`).
One child serves the whole task, started on first use and never restarted: a translator that died on one module would
die on the next, and each retry costs a launch plus a timeout. Closing its stdin ends it, so a killed build leaves no
translator behind.

With the boundary in place the macOS runner (`macos-26-arm64`) translates the whole tree — a 53 s shader target against
the 0.35 s it took to abort — so the dylib and the translation were never the problem. What differs is the process: the
task host also has shaderc and spirv-cross loaded, and the child has only taint. Those two link libc++ **statically**
(their only dylib dependencies are themselves and libSystem), while taint links `/libc++.1.dylib`, so the task host is
the one process holding both a private libc++ and the system one. That is consistent with the abort and would explain
why it never reproduced anywhere but that host, though the crash named no library and this has not been proven.

Each rule below was found by a validation failure, not by reading docs — see `WgslCompiler.cs`:

| Gotcha | Rule |
|---|---|
| Native lookup | `Taint` binds the name `"taint"` (not `libtaint`), and under `TaskHostFactory` `AppContext.BaseDirectory` is the SDK folder, so NuGet's `runtimes/<rid>/native/` layout is never probed. The project copies that one file flat beside the task and the child installs a `NativeLibrary.SetDllImportResolver` for the assembly, in that order |
| Probing cannot be made safe | a load failure that is catchable and one that aborts are the same call from the outside, so "probe cheaper" does not exist; the child boundary is the only thing that turns the second into a message |
| The child loads taint and nothing else | shaderc and spirv-cross link libc++ statically while taint loads `/libc++.1.dylib`, so a process holding both carries two C++ runtimes; the child exists partly so it never does. Do not compile or reflect over a shader in `WgslTranslatorServer`'s path — that is the whole reason its entry returns before the CLI does |
| Child selection | the apphost beside the compiler assembly first (`NFMWorld.ShaderCompiler[.exe]`), then the same DLL through `DOTNET_HOST_PATH`, because a copied apphost may have lost its executable bit. A candidate is accepted only once it **answers a probe**: one that starts and dies is indistinguishable from a live translator until it is asked something, and accepting it on `Process.Start` returning would mask the fallback it exists for. Both failures are reported together |
| Non-uniform derivatives | translation sets `TaintOption.AllowNonUniformDerivatives`; six fragment stages sample under divergent control flow |
| tint's `diagnostic(off, derivative_uniformity);` | the naga inside the shipped `wgpu_native` rejects `diagnostic` directives outright, while Chrome's Tint *requires* it (`select` evaluates both arms, so the dither sample sits under non-uniform control flow and every one of the 16 `Shapes` pixel modules is refused without it). Hence two members: `Wgsl` has the line stripped, `WgslBrowser` keeps it. `NFMWorld.Graphics.WebGPU.Smoke` only runs naga, so it cannot see the browser flavour break |
| `return;` after `discard;` | tint emits it and naga rejects an instruction after `return`, so it is stripped too |
| Bindings | SPIR-V decorations are renumbered before tint (uniform 0, textures 1..T, samplers T+1..), because HLSL's `b0`/`t0`/`s0` all land on set 0 binding 0 and WebGPU refuses that. `WebGpuInterop.TextureBinding`/`SamplerBinding` restate the same numbering for the backend |
| Vertex locations | glslang assigns them in declaration order, not by semantic slot, so the WebGPU backend maps `Semantic`/`Slot` to `@location` through reflection (`glslang-assigns-vertex-location-in-declaration-order`) |
| Stage interface | a fragment stage need not declare every vertex output; `WgslStageInterface.Reconcile` appends a dummy `@location(n)` parameter for each missing one, or pipeline creation fails on the interface mismatch |

There are no `.fxb` files, no `fxc.exe`, and no wine path; the old target that copied `.fxb` into publish is commented
out. To add a shader, drop the `.fx`/`.fxh` into `data/shaders/` — discovery is a glob, there is no `<CompileShader>`
item group to update. Two things that bite:

| Gotcha | Rule |
|---|---|
| Task host | the task is `net11.0` and loads out-of-process (`TaskHostFactory`); that is what lets its own project be rebuilt. It will not load under .NET Framework `msbuild.exe` |
| One-to-many | a `.fx` file can produce several techniques (`Nvg.fx` yields four, `Poly.fx` two), so nothing may name a bundle by `%(Filename)` |
| Incremental inputs | `CompileShaders` is skipped on a stamp, so anything that can change a bundle's *contents* must be an `Inputs` entry: the shaders, the headers, the task assembly, **`NFMWorld.ShaderCompiler.dll`**, `TaintSharp.dll` and `*taint*` beside it, and the targets file itself. Naming only the task assembly meant a compiler change (the whole WGSL stage was one) never invalidated existing bundles — the DebugDevServer tree kept WGSL-less bundles and failed at WebGPU pipeline creation. Point them at genuine files, or wildcards that can match none: a named input that does not exist makes MSBuild run the target on every build |
| Stamp is flavour-keyed | `ResolveShaderWgslFlavour` (after `BuildShaderCompilerTask`) names the stamp `shaders.wgsl.stamp` or `shaders.nowgsl.stamp` from whether the native sits beside the task, and that name is what the target *expects* to find. `ShaderCompileTask` writes the flavour it actually achieved (`NoWgslStampFile` when `WgslCompiler.Available` is false) and deletes the other, so a host whose native is present but unloadable never stamps itself healthy with bundles no WebGPU pipeline can use — it recompiles until the translator works, with the warning. `WgslCompiler.ProbeCore` has to recognise the failure `Taint`'s static constructor wraps in `TypeInitializationException`; the bare `DllNotFoundException`/`BadImageFormatException` filter let an unloadable native abort the whole shader build. Test only file existence in the target, and build paths with `Path.Combine` — a literal `\` in `Exists()` silently fails on Linux and macOS and would stamp every build there WGSL-less |
| Browser-only flavour | with `NfmwPreview=true` (a global property, so every project that compiles shaders sees it) `ResolveShaderWgslFlavour` expects `shaders.preview.stamp` and `ShaderCompileTask` gets `WebGpuBrowserOnly`: bundles carry only `WgslBrowser` and blank the rest. The task deletes every *other* stamp it was handed (`OtherStampFiles`) when it writes one, because a surviving `shaders.wgsl.stamp` would make the next full build skip compilation and build against browser-only bundles. Missing WGSL is an error in this flavour, not the warning it is otherwise |

`NFMWorld.ShaderSourceGen` still exists in the solution for the old FNA-style effect wrappers, but the game does not
reference it; new shader work goes through `NFMWorld.ShaderCompiler`.

---

## Serialization (TightPack)

`TightPack/` is the wire and on-disk format: a source-generated, reflectionless serializer shaped like MemoryPack.
MemoryPack still builds inside the solution (the `MemoryPack/`, `FixedMathSharp/` and `Maxine.Extensions/` submodules
reference it) but **no NFMWorld code uses it** — treat any MemoryPack reference in game code as stale.

- **Projects** — `TightPack` (runtime), `TightPack.Generator` (analyzer), `TightPack.Tests`, and
  `TightPack/benchmarks/TightPack.Benchmarks` (a hand-rolled harness, not in the solution: BenchmarkDotNet 0.15.8
  predates the `net11.0` moniker). Referenced by
  `NFMWorld.Library` and the gamemode plugins (`Private="false" ExcludeAssets="runtime"`), and by
  `NFMWorld.Server.SharedMemory` and `nfm-world`.
- **Attributes** — `[TightPackable]` replaces `[MemoryPackable]`; `TightPackOrder`, `TightPackUnion`,
  `TightPackIgnore`, `TightPackConstructor`, `TightPackOnDeserialized` are direct renames. A `[TightPackable]` type
  must be `partial`, and so must every type that encloses it.
- **API** — `ITightPackable<TSelf>` replaces `IMemoryPackable<TSelf>`; `TightPackSerializer.Serialize(in T)` /
  `Deserialize<T>(ReadOnlySpan<byte>)` replace the MemoryPack calls. The generic overloads constrain on
  `ITightPackable<T>`, so a generic helper that serializes `T` needs that constraint too.
- **No padding on the wire** — the generator only blits a struct after proving its layout has no padding at all.
  `StructLayout(Pack = n)` is honoured as the alignment cap for the struct that declares it, but it is not passed down:
  a struct nested inside a packed one keeps its own layout, so a padded tuple inside a `Pack = 1` struct still blocks the
  proof. Everything unproven is written member by member. `CarFrame` is one of those — it holds `(byte, ushort)` and
  `sbyte`+`fix64` tuples, so it stays member-by-member however the outer struct is packed.
- **Formatters** live in `TightPack/Formatters/`; `TightPackFormatterProvider` resolves the rest at runtime. Generated
  types hold their formatters in their own static fields and register them from a static constructor, so nothing is
  built by reflection and plugin assemblies stay unloadable (`UnregisterAssembly`).

| Gotcha | Rule |
|---|---|
| Value types from other assemblies | `fix64`, `f64Vector3`, `Int3`, `f64Euler` and `Nibble<T>` live in projects that do not reference TightPack and cannot carry `[TightPackable]`. Their hand-written formatters are in `NFMWorld.Library/Serialization/TightPackFormatters.cs`, registered from a `[ModuleInitializer]`. |
| `[TightPackAllowSerialize]` | Defers a member to the provider at runtime. On the *declaring type* it covers every member — the escape hatch for `required`/`init` members the generator cannot otherwise classify. |
| `required` members | Cannot be left unset by a plain `new`, so such a type is rebuilt through an object initializer; a type needing that is not filled in place. |
| Nested types | A nested `[TightPackable]` struct needs its own attribute — the outer one does not reach it. |
| Untyped serialization | `TightPackSerializer.SerializeUntyped(Type, object)` / `DeserializeUntyped(Type, ReadOnlySpan<byte>, ref object?)`, and `writer.WriteValue(Type, object?)` / `reader.ReadValue(Type, ref object?)`, go through `TightPackFormatterProvider.GetUntypedFormatter`, which builds an `UntypedFormatterAdapter<T>` by reflection once per type. Only a dynamic union and reflection-reached payloads use this; every static member is generic. |
| Union base | Serializing a derived event type directly writes no union tag. Round-tripping through a union means serializing as `type.BaseType`. |
| Formatter parity with MemoryPack | `TightPack/Formatters/` covers the same type surface: the BCL collections (`Stack`, `Queue`, `LinkedList`, `SortedSet`, `PriorityQueue`, `Collection`, `Observable`, the `Concurrent*` set, `SortedDictionary`/`SortedList`, `ReadOnlyCollection`, `ReadOnlyObservableCollection`, `BlockingCollection`, `ArraySegment`), `ISet`/`IReadOnlySet`, multi-dimensional arrays (rank 2–4), `Type`, `BitPackFormatter`, `InternStringFormatter`, `Utf8StringFormatter`/`Utf16StringFormatter`, `Brotli*`, and `DynamicUnionFormatter<T>`. Only `Type` and the collections are auto-resolved; the string encoders, `BitPackFormatter` and `DynamicUnionFormatter` collide with an existing formatter for the same type, so they are opt-in via `[TightPackCustomFormatter]` or an explicit registration. |
| `Brotli*` decompression | Every Brotli formatter declares its uncompressed length and refuses one above its limit (128 MB by default) before allocating. Keep that: the payload comes off the network. |
| `Stack`/`ConcurrentStack` order | Both enumerate top-first. `StackFormatter` writes bottom-first and the reader pushes, so the order survives; `ConcurrentStackFormatter` reverses the enumeration because `ConcurrentStack<T>(IEnumerable<T>)` pushes in order. |
| Collection lengths | `TryReadCollectionHeader` also caps the sum of all lengths in a message at its byte count, so nested collections cannot each claim the whole remainder. A formatter must call it once per collection, and every element must write at least one byte. |
| Blitted bools | The generator emits `TightPackBlit.NormalizeBoolean` for each `bool` in a blitted struct, because a payload can hold any byte there. The wire image is unchanged. |
| Null checks | `[assembly: TightPackNullChecks]` makes that assembly's types throw on a null struct, or a null (or missing) non-nullable reference member. Off everywhere in this repo. Collection elements are not checked. |
| Strict blitting | `[assembly: TightPackStrictBlitting]` stops structs holding a `DateOnly`, `TimeOnly` or `Rune` from being blitted, since a raw image can hold an invalid one. Off everywhere in this repo; turning it on changes the wire format of those structs. A struct with a `decimal` is never blitted: arithmetic on an invalid one can crash the process. |
| Compact types | `[TightPackable(GenerateType.Compact)]` opts one type into the small format: a bitset for bools, nulls and zeroes, prefix varints, flattened tuples and structs. `[TightPackDelta(order)]` writes an array or list of integers or structs against the previous elements (order 2 continues their last change; `Columns = true` stores each member's differences together, for data that is compressed afterwards), `[TightPackFixedWidth]` turns varints off, and `[assembly: TightPackSurrogate]` makes a foreign type such as `fix64` count as an integer. Only `RecordedFrames` uses it here. It has no member count, so any member change breaks old payloads, and moving an existing type to it changes that type's wire format. |
| Bit-packed collections | `BitPackFormatter` writes eight elements per byte, so its length header cannot satisfy `TryReadCollectionHeader`'s "one byte per element" bound — use `TryReadPackedCollectionHeader` and bound the group count yourself. |
| Sandbox formatter list | `PluginPolicy.GeneratedFormatterTypes` must name every formatter `TypeParser.BuildFormatterExpression` can emit, because a plugin that declares such a member constructs the formatter in its own static initializer. `PluginSandboxTests.SerializingAnEventWithProviderResolvedMembers_Works` covers it. |
| Perf hot path | Generated code writes a **tuple member element by element** (`MemberWriteKind.Tuple`) instead of routing it through `ValueTupleFormatter`, and the tuple/collection formatters cache their element formatters in static fields. Both exist because a provider lookup costs ~2.7ns against ~1.9ns for a cached field and ~1.1ns for a direct write, and a tuple pays it per element. Any new formatter that loops must hoist its element formatter out of the loop the same way. `TightPackBufferWriter` uses a `[ThreadStatic]` free list for the same reason: the lock it used to hold cost ~24ns, more than encoding a small payload. |
| Version gates | The wire format changed wholesale in the migration, so `SavedTimeTrial.OLDEST_PLAYABLE_VERSION` is 7 and `Rad3dPoly.CurrentTriangulationVersion` is 3. `RadpackType` byte values and union tags were *not* renumbered. |
| Blittable primitives | `LayoutProver.Primitives` lists only types whose memory image *is* their encoding. `System.DateTime` is deliberately absent: `WriteDateTime` uses `ToBinary()`, which differs from the raw image for `DateTimeKind.Local`. Never add a type there whose writer formats rather than reinterprets. |

---

## Assets & data

- Both the game project and `NFMWorld.Library` ship data with `None Include="data\**\*" CopyToOutputDirectory="Always"`.
  Follow that rule; don't invent a second asset pipeline.
- The browser head packs `nfm-world/data`, `NFMWorld.Library/data` **and** the built `data/` output into archives at
  build time — plugin DLLs only exist in the build output, never in the sources, which is why the output directory is
  in that list.
- **A shipped soundtrack never lives under `data/music/custom`.** That folder is user-writable, so a stable release
  excludes it entirely (`tools/desktop_release.py`'s `MUTABLE`) and the updater refuses every package path under it —
  the stage editor's imports go there and must survive an update. The mp stages' five tracker modules therefore sit in
  `data/music/mp`, and `StageMusicPackagingTests.EveryShippedTrack_ResolvesToAShippedFile` fails on any shipped
  `soundtrack(...)`/`soundtrackremaster(...)` that names `custom` or a file that is missing.
- RAD car/stage meshes are parsed by `NFMWorld.Library/Mad/Rad/RadParser.cs`; a `phyangulation` line selects the
  `Phyrexian` triangulation algorithm (see HoleyDiver below).
- **Never cache derived state in a serialized type's initializer.** A `[TightPackable]` type is rebuilt through its
  parameterless constructor and its ordered properties are assigned afterwards, so a value computed from a
  constructor parameter keeps the *empty* value. `Rad3d.MaxRadius` was
  `{ get; } = CalculateMaxRadius(polys)`, which meant every deserialized car and stage piece had `MaxRadius == 0`:
  its bounding sphere became a point and `RenderQueue` frustum-culled it as soon as its origin left the view
  (visible as pieces popping out mid-screen in replays, which always load embedded `.timetrial` data). Derive such
  values lazily from the property instead. `RadpackContentTests.RoundTrip_Model_KeepsComputedBounds` covers it.
- Native libraries live under `NFMWorld.NativeLibs/libs/` and are resolved by the `DllImport` resolver in
  `NFMWorld/WorldGame.cs` — add a new native file there, not next to the consuming code.

## Desktop updates and releases

- Branch builds remain GitHub prereleases. Push an explicit `vMAJOR.MINOR.PATCH` tag on the intended commit to publish stable. Tag in version and ancestry order. The stable job makes the release latest only after verifying all four desktop archives. Use `artifacts_only` on a manual workflow run to build without releasing.
- `tools/release_gui.py` drives that flow locally: it shows the pending commits, refuses a dirty tree / a tag that is not newer than the current stable / a commit that does not descend from it, creates the annotated tag, pushes the branch when needed, then follows the Actions run and verifies the published release is GitHub's latest with all four assets and their SHA-256 digests. `--check` prints the same preflight without side effects; `--dry-run` opens the window with tag and delete disabled. CI still publishes through `tools/desktop_release.py`.
- A stable tag builds the desktop packages, the server images (`server-images.yml`) and the web build (`web.yml`) in one run, because all of them share that run's anti-cheat key. The release is published only after all three succeed; then the images' `stable` tag moves and the web build is deployed. play.nfmw.net therefore updates only with stable releases. Deploy the production servers with every release (see `NFMWorld.Archive/ops/README.md`). To rebuild only the web page, run `web.yml` from the tag with the release run's ID.
- Clients read only `releases/latest`: the update appears after the stable workflow promotes a non-draft, non-prerelease release whose expected RID asset is uploaded with a `sha256:` digest. A pushed tag whose build failed stays invisible to them, and its tag can be deleted before retrying.
- Enter curated Markdown in the release GUI's **Release notes** field. The GUI saves it in the annotated tag body and CI uses it as the GitHub release body. A manually pushed tag with no annotation body falls back to commit subjects. Set `DISCORD_RELEASE_WEBHOOK_URL` in repository Actions secrets to announce newly published stable releases with platform links and the same release notes. A failed webhook warns without changing the release.
- Install the first stable package in a fresh writable folder. **Extras → Check for updates** is available in stable desktop builds only. The temp NativeAOT helper verifies `nfmworld-install.json` and the GitHub asset's SHA-256, then waits for clean game shutdown before replacing managed files. `data/cfg/`, `data/music/custom/`, `mods/` and unmanaged files are preserved.
- If an interrupted update blocks startup, keep `.nfmw-update/journal.json` and its `backup/`. With the game closed, restore the backed-up entries, remove only journal paths marked `hadOriginal: false`, then move `.nfmw-update` aside. Alternatively extract the stable archive into a fresh folder and copy user files separately. Logs are under `<LocalApplicationData>/NFMWorld/updates/`.

## Archive server

In-tree replacement for the Rust `nfmw-archive`. ASP.NET Core minimal APIs plus Razor Pages, EF Core on SQLite,
uploaded files on disk. `NFMWorld.Archive/ops/README.md` covers deployment configuration and the backup drill.

- **New-upload announcements.** `Archive__DiscordWebhookUrl` posts one embed the first time an
  upload becomes publicly listed (auto-verified at upload, or staff verification later); the
  embed links `/asset/{id}` using `Archive__PublicSiteUrl` (falling back to `Archive__PublicBaseUrl`).
  `Asset.AnnouncedAt` is set after Discord accepts the post. Failed posts remain eligible for a retry
  on the next change to the row or thumbnail worker pass. The `20261209110000_AssetAnnouncedAt`
  migration marks rows that were already listed, so enabling the webhook does not replay the
  archive, while pending or hidden uploads still announce on their first real listing.
  Inline announcements run after the database write and never fail it.
  A message's thumbnail is permanent, so a **stage** waits until its author or an administrator
  saves a custom image on `/asset/{id}/thumbnail`; `StageThumbnailModel.OnPostSaveAsync` releases
  the announcement. That editor is a web page, so the save necessarily happens after the upload
  is listed; the save is the only thing that posts a deferred stage. The thumbnail worker announces
  cars, stage pieces and wheels once an image is stored. If thumbnail generation is disabled, they
  announce at listing using the share icon when no image is available. Without
  `Archive__GamePreviewUrl` the stage thumbnail page cannot capture an image, so stages announce
  at listing too.
- **Time-trial announcements.** `Archive__DiscordTimeTrialWebhookUrl` (`TimeTrialAnnouncements`) posts one
  embed when `/tt/upload` records a time: a first entry, or a faster replacement (with an
  "Improved by" field against the previous ranked time); a slower retry that keeps the existing
  time announces nothing. A run nobody had beaten is titled as the new board record. The embed
  shows the entry's "Position" (`#N of M`, ranked by time then id like the page) and, when it
  pushed another driver down a place, a "Displaced" field naming that driver; a last-place run
  or an improvement that keeps its place has no Displaced field. `TimeTrialStanding.For` computes
  both from the board as it stood before the write. The embed links
  `/leaderboards?stageKey=…&carKey=…`. Empty disables it independently of the upload webhook
  above; there is no announced-at column, because the call site is the single save in the upload
  endpoint and a failed post is simply lost, never retried.
- **Asset pages.** `Pages/AssetDetail.cshtml` is the human-readable page for one upload at `/asset/{id}`
  (name, kind, description, creator, upload date, size, downloads, SHA-256, action button, and the creator's other
  public uploads). `/browse` and the account page link there; `/assets/{hash}` stays the download endpoint the game
  fetches, so the page renders only rows that endpoint would serve. An unlisted row's page is for its owner and staff
  only (404 for anyone else), because ids are guessable and the page shows the hash. No
  schema change: it reads the existing `Assets` row. The **Download** button is only for the uploader and staff;
  everyone gets the same **Save/Unsave** toggle the game client has, writing `SavedAssets` through the page's
  `Save` handler (signed-out visitors are sent to sign in), so the uploader and staff see both actions.
  `/assets/{hash}` itself stays public because the game fetches content by hash.
- **Creator filtering.** `/browse` has a Creator field and also reads a leading `@username` in the search box;
  `/assets/search` takes `author=` and the same shorthand, which is how the game's online stage and car search narrows
  to one creator. A profile's **View assets** button links to `/browse?author=<username>`. The match is the folded
  `UsernameNormalized` of a live account, so it is case/width-insensitive and never reaches a deleted account's
  uploads. `AssetSearch` owns both the shorthand parse and the query filter so the page and the API cannot drift.
- **Social surface.** `User` carries `Bio` and a content-addressed `Avatar*` set; `/profile/{id}/avatar` serves it
  (PNG/JPEG/WebP only, 2 MB), `/profile/edit` owns the form, and the public page shows the avatar, bio, counts and
  only a **View assets** button. Assets carry `CommentsEnabled`, denormalised `UpvoteCount`/`DownvoteCount`, and
  millisecond sort keys (`CreatedAtUnixMs`/`UpdatedAtUnixMs`) because SQLite cannot `ORDER BY` a `DateTimeOffset`;
  `ArchiveDbContext` fills those on save and the `SocialFeatures` migration backfills old rows. Votes are one
  `AssetVotes` row per account/asset (unique index), signed-in only and refused on your own upload; the stars shown
  are `5 × up/(up+down)`. Comments (`AssetComments`) are signed-in, length/rate limited and soft-deleted; the
  uploader or any moderator toggles `CommentsEnabled` from the asset page or edit form. `Reports` is polymorphic
  over assets, comments and profiles; `/report` submits, `/moderation/reports` resolves/dismisses, and one reporter
  cannot keep an open report on the same target. `/browse` takes `sort` (`popular`, `rated`, `recent`, `updated`,
  `votes`) and `time` (`today`…`all`); `AssetBrowse` owns the names and cutoffs. Rules and display helpers live in
  `NFMWorld.Archive/Data/AssetSocial.cs`.
- **Preview in 3D.** `/asset/{id}` frames the upload's preview in an `<iframe>` and each `/browse` row keeps a small
  `3D` link (`AssetPreview.Url`), for the kinds that have a view: `Stage` opens `preview=stage`,
  `Car`/`StagePiece`/`Wheel` open `preview=model`, everything else gets no frame. Both are gated on
  `Archive__GamePreviewUrl` (a deployment setting, `https://play.nfmw.net/preview` in the image so the frame loads the preview head; empty hides them) and name this archive as `archive=`, which the game
  fetches cross-origin through the `CorsPolicies.CrossOrigin` policy. **The frame needs `AssetPreview.FrameOrigin` in the
  page's CSP `frame-src`** — without it the browser refuses the frame and the page shows an empty box with no error the
  server can see. `frame-ancestors 'none'` and `X-Frame-Options: DENY` stay: they stop others framing the archive, not
  it framing the game. The preview is https, so a local archive serving `http://` fails the game's own asset fetch as
  mixed content — test it over https. Don't build the URL anywhere else — a second copy drifts from the game's parsing.
- **Download landing.** `/download` (`Pages/Download.cshtml`) is the public get-the-game page: stable
  (`releases/latest`), dev prereleases (`releases`) and the web build at the preview head's origin
  (empty `GamePreviewUrl` falls back to `https://play.nfmw.net/` for the link; the hero needs the
  configured origin, since CSP `frame-src` only admits it then). The wide 21/9 hero frames the **full
  game** at that origin with `?attract=1` — the main menu's attract shots, never advancing — behind a
  `pointer-events: none` iframe. It is a plain in-page frame, not the shell's persistent `preview-host`
  aside, so SPA navigation away destroys it and returning reboots the full runtime (heavier than the
  preview head; that is the cost of the real attract screen). Earlier heroes framed the preview head
  on a stock stage, which 404'd: stock stages are deliberately not served from `/assets/{hash}`
  (`012fe694`). Attract mode itself: `main.js` reads `?attract=1` and calls
  `Program.SetAttractMode(true)` before `Main`, setting `GameSparker.AttractOnly`; `MainMenuPhase`
  then forces `EnableUiInput` off, hides the PRESS ANY BUTTON prompt, and blocks every advance path
  (`BeginTransition` guard plus early returns in `KeyPressed`/`MousePressed` — the Enter shortcut
  assigns `_transitionTime` after `BeginTransition`, so the handler guard is load-bearing). A preview
  `?hash=` request still wins and never enters the menu phase. The web build's main menu links here: a browser-only DOWNLOAD GAME chip
  (`MainMenuView.DownloadChip`, `OperatingSystem.IsBrowser()`), opening `ArchiveEndpoint.Url + "download"`
  via `AccountManager.OpenDownloadPage`.

  **The frame is booted once per visit, not per page.** It is a whole .NET runtime — ~970 ms of CPU here, of which
  `dotnet.create()` alone is ~737 ms and the shader link ~375 ms — so every navigation that reloads it pays that again
  while the next *asset* costs only a radpack fetch. Measured on the local build, a swap re-renders ~100 ms after the
  click, with the radpack request leaving ~10 ms after it. `Pages/Shared/_Layout.cshtml` therefore renders the site shell:
  `.page-columns#page-columns` holds `#main-content` (the swap target, and where the page body renders) **beside** a
  single `aside#preview-host`. `wwwroot/js/shell.js` intercepts same-origin `<a>` clicks, fetches the next document and
  replaces `#main-content`'s innerHTML, so the frame is never in the replaced subtree. **Never move, re-parent, remove
  or re-src that frame** — any of the three destroys its browsing context and re-pays the boot; that is the one rule the
  whole file exists for. A page with no preview only hides the aside (`hidden` plus the grid's `preview-on` class); the
  runtime keeps running, so coming back is instant.
  Browse thumbnail hover reuses that same frame after 2.5 seconds, positioning the host over the
  thumbnail without reparenting it; leaving the thumbnail hides it again.

  `<iframe>` is in the layout, not the page: `AssetDetailModel` publishes `AssetPreview.PreviewRequest` through
  `ViewData["Preview"]` and the layout frames it, which is what gives a cold load (or a script-less visit) a working
  preview with no JS. `shell.js` reads a page's preview state out of the *fetched* document — its `#preview-host`
  hidden-ness and its iframe's query string — and never attaches that document's own frame.

  Switching assets is `postMessage`, not navigation: `{type:'preview', hash, mode, archive, title}` posted to the frame
  at the game origin, deduped on the hash already delivered. The frame answers `{type:'ready'}` when its runtime is up,
  and the shell holds the last request until it does. On the game side `main.js` accepts a message **only from
  `window.parent`**, and `Program.SetPreviewAsset` hands it to `GameSparker.ShowPreview`, which does
  `Phases.SetRoot(new ArchivePreviewPhase(request))` — the old phase disposes, the device, the runtime and the compiled
  shaders survive. The swap is applied at the start of a frame, never inside the message handler, because it rewrites
  the phase stack.

  Partial navigation is conservative by design: only same-origin `GET` `<a>` clicks, and any non-`text/html` or
  non-`ok` response, missing shell element, thrown fetch, cross-origin link, `[download]`, `target` other than `_self`
  or `data-spa="off"` falls back to the browser's own navigation. A page whose body brings its own `<script>` (the
  sign-in page's Turnstile widget) is detected in the fetched document and navigated to in full, since `innerHTML`
  does not run scripts. Form `POST`s are never intercepted. The header is not rebuilt either — only its `aria-current`
  is copied across, because replacing it would destroy the sign-out form on every click.
- **Website styling.** Razor pages use self-hosted Blades CSS 3.1.1 (`wwwroot/lib/blades/`, MIT license included).
  Keep local layout tweaks in `wwwroot/css/archive.css`; use Blades semantic HTML, `.container`, `.grid`, and
  `.overflow-auto` rather than rebuilding its controls. No npm or frontend build step is needed. Layout is
  `.page-shell` > `.page-columns` (one column; two at ≥900px when it carries `preview-on`) so the preview sits beside the
  content without either element moving in the DOM.
- **Content lists.** `AssetLists`/`AssetListEntries` group public assets for the game: a PvP car pool, the
  stages a competition runs. A list is addressed by its immutable `PublicId` (32 hex, generated once), never by its
  name, so renaming it cannot break a saved game rule; the game refers to it as `list:<publicId>`. `GET /api/lists`
  and `GET /api/lists/{publicId}` are public and CORS-enabled, but only ever return assets that pass `Listed()` — a
  membership survives an asset being hidden or taken down, and the list simply stops showing it. Administrators
  manage lists at `/admin/lists` (create, publish, delete, add/remove/reorder) and the public pages are `/lists`
  and `/lists/{publicId}`; `/asset/{id}` lists the published lists it belongs to. A list may pin one asset kind, and
  membership is refused for anything else. Unknown list ids are refused by the game rather than falling back to
  "all cars", so a curated pool cannot silently widen. The game keeps a snapshot in `MultiplayerCarLists`
  (`NFMWorld.Library/Mad/Multiplayer/`), refreshed by the lobby client, the lobby server and the game master;
  `MultiplayerCarRestriction.Find("list:<publicId>")` resolves it, the garage lists the pool's members from
  `/api/lists/{publicId}`, and the pre-race check refuses a car outside it. The built-in restriction options are
  NFMM only; ELO pools exist solely as archive lists, so they can be curated without shipping a build. A list
  restriction holds a `HashSet`, so record equality compares the set by reference: `Find` returns one cached
  instance per snapshot and picker re-entry decisions compare `Id`, or the car picker reopens itself forever. The
  match-lobby rules cache (`_configFields`) must be invalidated when the snapshot refreshes.
- **Trust boundaries.** Accounts are the archive's; ratings are only written by a request signed with a trusted
  server key, and only the lobby holds one. A game master is run by anyone, so it reports a finished race to the
  lobby (`LOBBY_RESULTS_URL`) and the lobby forwards it to `/results/match`.
- **Username changes** are on `/account/security` (`UsernameChange.TryChangeAsync`, `Archive:UsernameChangeCooldown`,
  default 30 days; `User.UsernameChangedAt` is null until the first change, so a new or Discord-generated name can be
  fixed straight away). Staff renames (`ModerationService`) neither obey nor consume the cooldown. The old name is
  freed immediately and the pair is kept in `AuthAudit` (`username_change`). Live lobby connections keep the old name
  until they reconnect.
- **Sessions** are opaque tokens stored as `selector.SHA256(secret)`; the plaintext is only in the response and the
  client. A security stamp on the user revokes every session at once.
- **Encrypted radpacks.** `RadpackCipher` (`RAE`, version byte, sealed radpack; the body is compressed before sealing)
  is what the archive stores and serves when `Archive__EncryptAssets=true` (off by default). The content hash stays the
  plain radpack's, so hash a download only after `RadpackCipher.Plain`, with `ContentHashes.OfAsset`; `RadpackSerializer.Deserialize` opens sealed
  input itself. The key is in the guard module (derived from the replay key), so only stable releases and stable server
  images read them: dev, source and pre-guard builds cannot, and turning the setting on seals existing uploads for good
  (`AssetEncryptionMigration`). Legacy `.rad` uploads, stock packages, avatars and recordings are not sealed.
- **Radpack layout.** `RAD`, the type byte with its top bit set, the unpacked length and one zstd frame. Radpacks
  without that bit are bare deflate; they stay readable and keep their bytes and hash. A zstd radpack's hash covers the
  *unpacked* body (`ContentHashes.OfAsset`), so a zstd update or another level never changes an asset's identity.
  Never use a plain SHA-256 of the file as an asset's hash. `FileStorage` has a streaming copy of that rule.
- **Content-addressed storage.** Every upload is stored under its own SHA-256 (`FileStorage`), so a re-upload of the
  same bytes resolves to the same path — never delete a rejected upload without checking no row still references the
  hash.
- **Edge caching.** `GET /assets/{hash}` is `immutable` for a year at both browser and edge
  (`Cache-Control` plus `CDN-Cache-Control`), so a Cloudflare Cache Rule makes it a one-time origin fetch; the rules
  and zone settings are in `ops/README.md`. Cloudflare does not cache the path by default (no file extension). Because
  of the year-long TTL, every surface that changes a hash's visibility, bytes or download name must call
  `HttpContext.PurgeAssetsAsync(...)` (`Cache/CloudflareCache.cs`): the asset endpoints, the edit/delete pages,
  `AssetModeration` and the bulk `unlist`/`relist`. The hook is opt-in (`Archive__CloudflareZoneId` /
  `Archive__CloudflareApiToken`) and never fails the action on a Cloudflare error.
- **CORS is per route group, and it covers the game client.** One policy, `CorsPolicies.CrossOrigin`
  (`NFMWorld.Archive/CorsPolicies.cs`), is applied with `.RequireCors(...)` to the `/auth`, `/assets` and `/tt`
  groups in `Program.cs` and the endpoint mappers. It admits `GET`/`HEAD`/`POST`/`PUT`/`PATCH`/`DELETE` with
  `Content-Type`, `Authorization`, `Range` and `If-Range`, and exposes `Content-Length`, `Content-Range`,
  `Accept-Ranges` and `Content-Disposition` for the ranged download. Two callers need it: the browser preview page
  (`index.html?hash=…` on `play.nfmw.net`) fetching a radpack, and the whole browser build of the game, which is
  served from a different origin than the archive so its sign-in, asset search and uploads are cross-origin.
  `Archive:CorsOrigins` (`Archive__CorsOrigins`, default `*`) is a comma-separated allowlist. Credentials stay off:
  the client sends its session as a bearer header, so `AllowAnyOrigin` reveals nothing, and Razor pages are outside
  these groups so the cookie-authenticated site stays unreadable from another origin. A deployed archive older than
  this policy answers no `Access-Control-Allow-Origin` on `/auth/*`, which makes web sign-in fail at the preflight.
- **Two upload surfaces, one rule set.** `POST /assets/upload` (the game client) and `Pages/Upload.cshtml`
  (the website) both publish data assets, and they must refuse the same inputs: signed in, `Archive:ReadOnly`,
  `AssetKinds.IsPublishable`, the `.radpack`/`.rad` extension allowlist, `AssetKinds.IsUploadExtensionAllowed`
  (a bare `.rad` model has no kind of its own, so it can only claim Car/StagePiece/Wheel), the size cap, the
  out-of-process validator, and the kind-inside-the-file check. Those gates live in one place now — `AssetUpload`
  (`CheckClaim`, `StoreAndValidateAsync`, `NormalizeName`/`NormalizeDescription`) — so both callers and the edit page
  cannot drift; the website silently lost its extension check once and stored a `.txt` with no validation at all.
  Replays have no website path: `IsPublishable` excludes them, and only `/tt/upload` ranks a time, after simulating it.
- **CRUD is owner-scoped.** `GET /assets/mine` lists the account's own rows (hidden and taken-down included, because
  they are still theirs to fix); `PATCH /assets/{id}` changes name/description/`IsPublic`; `PUT /assets/{id}/content`
  replaces the bytes; `DELETE /assets/{id}` removes the row and its file. `IsTakedown` is administrators-only — an
  author resubmitting their own edit form must not un-hide a moderated row — and only the owner may replace content,
  while an administrator may also rename or delete. `Pages/AssetEdit.cshtml` (`/asset/{id}/edit`) is the website's
  half and applies exactly the same rules; the account page and the asset page link to it, and the account page has
  its own inline delete.
- **Administrator controls on an upload.** `/asset/{id}/edit` carries a staff panel (administrators only) with
  **Content lock** and **Transfer ownership** (`AssetModeration.SetContentLockAsync`/`TransferAsync`; logged as
  `ModerationActionKind.LockAsset`/`UnlockAsset`/`TransferAsset`). A lock stops the uploader (and a moderator) from
  deleting the row — `DELETE /assets/{id}` and both delete forms refuse it, only an administrator may delete.
  Replacing a published locked asset does **not** touch its live bytes: the new file is staged in
  `AssetPendingVersions` (`AssetUpload.StagePendingReplacementAsync`), the asset stays `Verified` and listed, and the
  moderation queue shows `Pending replacement` with the pending hash. Verifying promotes the staged hash into the
  row (old replays unrank, old bytes are deleted); rejecting drops the staged bytes and leaves the live version.
  A locked asset that is not listed has no live version to protect, so a replacement rewrites the row and forces
  `ReviewStatus.Pending`. Transfer needs a live account and keeps the row's id, bytes, lists and verification.
  `IsAiGenerated` is a separate uploader
  declaration (set at upload, toggled on the edit page and through `PATCH /assets/{id}`), exposed as
  `isAiGenerated`/`isContentLocked` on the asset JSON DTOs. `Pages/Shared/_AssetBadges.cshtml` draws the padlock and
  AI chips on the asset page, browse cards, moderation table and account list.
- **A replacement is not an upload.** `AssetUpload.StoreAndValidateReplacementAsync` validates the stored bytes as
  what they are (radpack first, then legacy `.rad` for a model kind) instead of trusting the submitted file name, so a
  legacy row can be replaced by the radpack the editors always produce. The row keeps its id and owner, which is why a
  published link and an inventory entry survive an update; one row per distinct file stays an invariant, so replacing
  with bytes already published under another name is refused.
- **Removing unranks its replays; replacing does not.** `TimeTrialInvalidation.InvalidateForRemovedAsync` (delete,
  takedown, reject) fills the key index and clears `IsValid` only on rows whose stage/car key belonged to the removed
  content and no longer has an available asset (listed, validated upload, or listed stock); earlier Old boards are
  untouched. A replacement (`RefreshKeysAfterReplacementAsync`) never invalidates: if the new bytes are
  gameplay-identical the board simply continues, and if not, the old key has no asset any more and its board is
  **Old**. Old is *derived* (`GameplayKeyIndex.AvailableKeysAsync`), not stored, and shown as `GameplayKeyIndex.OldLabel`
  (" (Old, yyyy-MM-dd)", the UTC date of the newest valid replay on that key) on `/leaderboards`, `/tt/replays` names and the moderation rows; an Old board is frozen
  (`/tt/upload` refuses its key with an "it has been updated" message) and publishing the old content again revives it.
  Invalid rows are excluded from `/tt/leaderboard`, `/tt/replays` and
  `/tt/replay/{id}`, and a later re-simulation of the same (user, stage, car) restores validity. Never delete a replay
  row for this: the player's history is theirs, the ranking is what the missing bytes invalidated.
- **MY CONTENT** is the in-game CRUD surface: WORKSHOP → MY CONTENT, a full-screen overlay
  (`MyContentView` + `MyContentController`) over `UiState.MyContent`. It lists
  `AccountManager.ListOwnedAssetsAsync` and renames, hides/re-lists and deletes through the same endpoints. The
  controller owns the list, the rename modal and the delete prompt (always `MessageWindow.ShowYesNo`), and
  `MainMenuPhase` only pushes it and routes keys — the same shape as `ReplayBrowserController`. It is deliberately
  *not* in the garage, whose INVENTORY page lists owned cosmetic items. The editors use
  `ArchivePublishDialog` to publish a new upload or replace an owned upload explicitly selected by ID.
  `/assets/publish` supports initial visibility, and `/assets/{id}/publication` saves replacement bytes and metadata together.
- **Validation is out of process** (`NFMWorld.Archive.Validator`). `TimeTrialSimulator` is synchronous and cannot be
  cancelled, so the archive runs it as a child process with a wall clock and kills it. A time trial is ranked only by
  that simulation's tick count, never by a number the client sends. `Archive:ValidatorPath` must point at the built
  executable — uploads are refused with "Validator is not configured on this server" without it. Development
  auto-discovers the sibling project's build; deployed archives must set it. The Dockerfile publishes the
  validator to `/validator` and sets both `Archive:ValidatorPath` and `Archive:ValidatorWorkingDirectory`.
- **Web account protection.** `TurnstileVerifier` checks Siteverify with a ten-second timeout, exact hostname
  allowlist and per-form action. Outside Development, set `TURNSTILE_SECRET` and comma-separated
  `TURNSTILE_HOSTNAMES`; missing settings fail closed. Development uses Cloudflare's public test key pair and skips
  hostname/action matching (dummy hostname, no action); Siteverify success is still required. The archive launch
  profile selects Development on localhost:5288. Never deploy with that environment. The site key is public. Web sign-in, all password registration and Discord OAuth initiation require
  verification; Discord start is an antiforgery-protected POST. Native `/auth/login` remains password/throttle-only.
  The login page renders one widget for the selected `flow` (`signin`, `register`, or `discord`); switching flows
  reloads the page with a fresh widget. The game opens `/account/login?flow=register` for registration.
- **Client.** `AccountManager` (`nfm-world/Mad/Account/`) talks to `/auth/*` directly and persists the token through
  the VFS write root; the menu's ACCOUNT item opens `AccountView`. Every account request and response goes through
  `AccountJsonContext` (`NFMWorld.Library/Accounts/AccountJson.cs`), the source-generated metadata for those DTOs —
  never `new { ... }` with `PostAsJsonAsync`/`JsonContent.Create`, and never a bare `ReadFromJsonAsync<T>()`.
  `ArchiveMount` mounts the asset store as a read-only
  VFS layer after local content. It reads `archive/<sha256>` directly from `/assets/<hash>` without a remote listing
  or name-to-hash manifest; existence/enumeration only know assets already fetched. Online search/listing needs
  explicit endpoints, not a VFS-wide asset index.
- **Discord sign-in from the game.** The account dialog's SIGN IN WITH DISCORD (`AccountManager.LogInWithDiscordAsync`)
  keeps a random secret, opens `/account/login?flow=discord&device=<sha256(secret)>` and polls
  `POST /auth/discord/device/poll` with the secret. Only the hash is in the URL, and the page shows a short code
  (`DeviceLogin.Code`) the game shows too, so someone sent a link cannot silently hand their account to an attacker's
  game. `OauthPending.DeviceHash` carries the hash through the OAuth state; the callback then writes a
  `DeviceLoginGrant` (5 minutes, single use) instead of a browser session cookie, and the poll issues the session, so
  no token is stored. Unknown, expired and pending grants all answer `202`.

| Gotcha | Rule |
|---|---|
| Razor page items | `.cshtml` under `Pages/` is picked up as plain `Content` in this project and gets served verbatim as a static file; the csproj declares `<RazorGenerate Include="Pages\**\*.cshtml" />` explicitly |
| `_ViewImports` | must sit at `Pages/_ViewImports.cshtml`, not `Pages/Shared/`, or the layout and tag helpers do not apply to subpages |
| Untrusted decompression | `Deflate.Decompress(source, maxOutputBytes)` and `RadpackSerializer.Deserialize(data, maxDecompressedBytes)` are the bounded overloads; the unbounded ones are for data this build produced |
| Login enumeration | a missing user still pays for a password hash (`PasswordHasher.DummyHash`) and returns the same error as a wrong password |
| Reflection JSON in a trimmed build | only works for a type the linker keeps. `PluginTypes.linker.xml` roots `NFMWorld.Library` (and `NFMWorld.UI`/`DriverInterface`/`Math`) wholesale, so a skin manifest still parses with the reflection switch on — measured with the real descriptor. A type nothing roots and nothing constructs loses its constructor, and deserialization then throws "no parameterless constructor ... is not supported" (measured on `PublishTrimmed` net11). Anonymous types are worse: `JsonContent.Create(new { ... })` in the browser head throws `ConstructorContainsNullParameterNames` because trimming strips the constructor parameter names the metadata builder reads. So the game assembly's wire DTOs go through a `JsonSerializerContext` and pass its `JsonTypeInfo` (`AccountJsonContext`); `NFMWorld.Library` types can stay reflective |
| Uploaded files | are served with a download disposition and `nosniff` and belong on a separate origin; the in-app endpoint is a development convenience |
| `DateTimeOffset` ordering | SQLite refuses to `ORDER BY` a `DateTimeOffset` (stored as TEXT), throwing `NotSupportedException` at query time. Order by `Id` instead — it follows creation order — or sort in LINQ to Objects when the result set is already bounded. Both `/browse` and `/assets/search` hit this |

## Multiplayer lobby (client)

`nfm-world/Mad/Gameplay/LobbyPhase.cs` (WebSocket to the lobby) and `nfm-world/UI/Routes/LobbyView.cs` (Sx, main-menu
palette). One lobby; whether a race is rated is chosen per race, not by a menu page.

- **Endpoint is a build property**, not a setting — `LobbyEndpoint`/`LobbyPort`/`LobbyInsecure` in
  `NFMWorld.Game.csproj`, emitted as `AssemblyMetadata` and read by `LobbyEndpoint.cs`. `Debug` points at a lobby on
  this machine (`127.0.0.1:7001`, plain `ws`); `DebugDevServer` is the same kind of build with the dev stack's
  `lobby-dev.nfmw.net:443`; `Release` is `lobby.nfmw.net:443`. Deployed lobbies are `wss`, because the client presents
  its session token on this socket; `LobbyInsecure` is only true when the configured host is loopback, and every
  deployed lobby therefore sits behind a TLS terminator that answers `ws` on 443 with `400`.
  `connect <host> [port] [ws|wss]` reaches any other lobby and picks the scheme the same way: plain `ws` for a
  loopback host, `wss` otherwise unless the third argument says which. `NFMWorld.Library`'s `ArchiveEndpoint` follows
  the same split (`http://127.0.0.1:5000`, `http://dev.nfmw.net`, `https://nfmw.net`), and `DebugDevServer` is
  declared in `Directory.Build.props` so it also gets `DEBUG`, symbols and `Optimize=false` — the SDK only
  special-cases the literal name `Debug`.
- **The port is the lobby's HTTP/WebSocket listener** (`LOBBY_HTTP_ENDPOINT`, default 7001), not the game master's
  ENet port. A public lobby must sit behind a TLS terminator that proxies `wss` to it.
- **One transport per phase, and the phase owns it.** `LobbyConnection.TryOpen` is the only entry point (menu item and
  the `connect` command), so the browser guard and `ENetMultiplayer.Init` live in one place. `Dispose` must call
  `transport.Stop()` — otherwise the server keeps a ghost player and the receive loop runs for the process.
- **The view reads `UiState.Lobby` only.** The phase writes it from `GameTick`. `LobbyView.Actions` carries every
  callback; a game row opens `LobbyPage.Match` (`OpenSession`), because a button stops the press reaching its row.
  The room stays vanilla-shaped: a fixed **ROOM PLAYERS** rail, a games table (`Stage`/`Host`/`Players`/`Status`) and
  room chat. CREATE and a game's match lobby replace the games/chat area, not the rail.
- **A game is viewable before joining.** `LobbyPage.Match` renders the selected `LobbySession` (`UiState.Lobby`):
  its slots, status, gamemode, options and chat, with JOIN before the start and WATCH once it is racing. The server
  publishes the gamemode, its parameters and bot slots in `S2C_LobbyState.GameSession`, so a non-member can read a
  game without loading its plugin; the client labels the parameters from `GamemodeCatalog.ConfigFields` (cached per
  gamemode in the phase, never read by a view slot).
- **Lobby state is broadcast on change, not on a timer.** `LobbyExec` only publishes after a prune or
  a timeout; every path that alters visible player/session state (identity, create, join, leave,
  start, finish, moderation disconnect) must call `LobbyStateBroadcaster.BroadcastToAll`. The
  countdown itself is client-side (`UiState.Lobby.NowUnixMs`), so a lingering finished game does not
  need per-second server broadcasts.
- **Status is the match lobby's main panel.** It shows `WAITING FOR PLAYERS`, `RACE LIVE` or `GAME
  FINISHED`, with a standings table: final `SessionStanding`s after the race, or a live order while
  it runs. The old details card is gone; only the **Stage** row remains, and hovering the stage name
  opens `PREVIEW STAGE` (the stage's `desc()` briefing) and `GAME RULES` (gamemode/host/slots/options)
  popovers. Live order is PvP's `PvpServerGamemode.GetLiveState`, pushed by the GM to the lobby every
  two seconds (like chat) and forwarded to everyone not driving that race; the client applies it to
  the viewed session only, so room rows do not churn.
- **A finished race lingers for a minute.** `ReportMatchResultsAsync` stores self-contained
  `SessionStanding`s (names/cars/colours, so a later leave cannot blank a placing) and a
  `ClosesAtUnixMs` deadline; `PruneFinished` keeps the session until it passes, then clears the
  players' membership. The room row and match status show the countdown; `LobbyPhase` ticks
  `UiState.Lobby.NowUnixMs` while any finished session exists. `S2C_SessionLiveState` carries the
  live order and `S2C_LobbyState.GameSession` carries the final rows + deadline.
- **Chat has two channels on one transcript.** `LobbyChatLine.SessionId` is zero for room chat and the game id for
  match chat. The client sends `C2S_LobbyChatMessage.SessionId` (`0` in the room, its current game in a match view);
  the visible page chooses, not membership — a player who backs out to the room while still in a game must not turn
  room chat into game chat. The server refuses a session the sender is not in, and `ChatManager` routes room chat to
  everyone but match chat only to members. `GameOrchestrator` forwards a match-lobby line to the running race over `/race-chat`, and
  `RaceOrchestrator` forwards in-game chat (players and system lines) back over the lobby's `/race-chat`, so people
  waiting in the match lobby see the race talk. Both directions are HMAC-signed and versioned; neither reports the
  other's line back (no echo). The GM derives the chat URL from `LOBBY_RESULTS_URL` (same origin, path `/race-chat`);
  `LOBBY_CHAT_URL` overrides it when the lobby's chat endpoint is elsewhere. Live order uses the same
  derivation at `/race-live`, with `LOBBY_LIVE_URL` as its override.
- **Discord chat bridge (optional).** `DISCORD_WEBHOOK_URL` relays lobby *room* chat
  (`SessionId 0` only — match chat has its own race relay) to a Discord channel as webhook posts
  under each sender's name; `DISCORD_BOT_TOKEN` + `DISCORD_CHANNEL_ID` run a Remora.Discord
  gateway bot (`Remora.Discord.Gateway` 14.0.0) whose messages in that one channel are broadcast
  into the room as `[Discord] name` by `ChatManager.BroadcastFromDiscord`. The two directions are
  independent and both opt-in; neither is configured in the default compose stack.
  The inbound path bypasses `HandleChatMessage`, so Discord lines can never run `/` moderation
  commands or be muted/banned — the bridge channel's own moderation is the control. Loop safety
  is structural: outbound posts arrive back as webhook/bot authors (refused), and
  `BroadcastFromDiscord` never relays out. Webhook usernames mask "discord" (Discord refuses
  them) and `allowed_mentions.parse` is empty both ways round. The bot requests only
  `GuildMessages | MessageContent` intents (assigned, not OR-ed over Remora's default Guilds
  subscription) — Message Content is the one privileged intent, and it must be enabled in the
  Discord developer portal. A gateway failure logs and leaves the lobby running.
- **The create page's stage list has two sources.** It renders `UiState.Lobby.CreateStages`, which
  `LobbyPhase` fills on open (`LobbyStageSelection.ShowLocal`) and filters: LOCAL is the shipped stages a session may
  use, ONLINE is the public archive searched on Enter (`GarageController.ContentClient`, `"Stage"`, eligible rows
  only). Selecting a stage that `MultiplayerContentPolicy` refuses sets the selector's restriction and never becomes
  the session's stage. The chosen stage survives a source switch — a public pick is re-added as its own row — so the
  highlight and `Lobby.SelectedStage` never disagree. The page is full-area, with the stage browser beside the
  gamemode/max-players/bots/options column; CREATE keeps the page open until the server lists the new game and then
  opens its match lobby.
- **Accounts are required.** `LobbyConnection.TryOpen` prompts for sign-in on the main menu before connecting;
  successful sign-in continues into the requested lobby on the game tick. Identity is sent only after authentication.
  The server refuses missing/invalid tokens and archive outages or missing `ARCHIVE_URL`; there is no guest fallback.
  `S2C_Authenticated.SessionRejected` clears the saved token only when the archive definitively rejects it, not for
  outages or duplicate-account refusals. Unauthenticated connections cannot act or receive lobby snapshots/chat.
  **One account, one connection, newest wins**: the connection that authenticates an account takes it over and the
  older one is refused and closed. Refusing the *newcomer* instead locked a player out for good — a socket that dies
  without a close stays in the registry until its receive loop ends, so their own reconnect was refused and every
  retry after it. Account changes still require reconnecting.
- **An evicted connection is not retried.** The server closes it with `PolicyViolation` after the refusal packet, and
  `WebSocketMultiplayerClientTransport` treats that status as final: reconnecting would take the seat back and evict
  the connection holding it now. A send that fails or a close that goes unanswered aborts the socket server-side, or
  the peer's receive loop never ends and it keeps its account seat for the life of the process.
- **A session always has a present owner.** Only the creator may start a race and the client hides START for
  everyone else, so `SessionManager` never leaves a session holding a departed creator: `RemovePlayer` (used by the
  disconnect handler, LEAVE and CREATE) drops the player and then either ends the session (nobody left) or hands
  `CreatorId`/`CreatorName` to the lowest remaining human slot, re-owning every bot to them (a bot is simulated by
  the client that fielded it). Creating a session leaves the one you were in first, and JOINing the session you are
  already in is a no-op. Without that, closing the game with a session open left it listed and joinable at
  `0/4`-with-a-name while nobody could start it — which is what made "close the game, reopen, join your old
  session" possible.
- **The handshake waits for an answer, and every request is answered.** `LobbyPhase.UpdateHandshake` re-sends
  `C2S_Authenticate` every 5 s (three attempts) instead of firing it once, and only then says the lobby did not
  answer; REFRESH retries it. On the server, `HandleAuthenticateAsync` wraps the verification so an unexpected
  failure is still refused rather than ignored, and a repeated token on an already-authenticated connection replays
  the acceptance instead of returning silently — that silence was indistinguishable from a reply lost on the wire.
- **Where players reach a game master** is `GM_PUBLIC_ADDRESS`, a
  `privateHost=publicHost[:udpPort][,...]` map applied by `GameMasterRegistry`. The lobby almost never
  reaches a GM at the address players do (compose network, tunnel, private LAN), and the wire carries a
  `CompactIpAddress`, not a name — so the lobby resolves the *public* host and sends that address.
  Unset, players are told the same address the lobby uses. The dev entry form is
  `host:udpPort+httpPort`; production is an SRV lookup, whose HTTP side is assumed to be `https://host:443`.
- **Pausing is local.** `RacePhase.IsPaused` shows the pause menu; only a `LocalRaceHost` also stops the tick
  (`GameTick` returns early). Online the world keeps running, the client just stops driving, and `RaceState` is left
  alone. `RaceHudView.Actions.Restart` is null online, so RESTART is not offered. Quitting an in-progress online race
  calls `IGamemode.Forfeit()` (PvP sends `ForfeitEvent`) and then drops the ENet transport in `Dispose` — the server
  places the leaver last and carries on for everyone still racing; the race only ends early when every player has
  forfeited.
- **Wasted credit.** `CarPhysics.LastDamageFrom` survives subsequent stage damage until two seconds of upright,
  damage-free wheel contact without skidding, or repair/reset. `PlayerState.DamageSource` carries the owner's credited
  roster index plus one (zero means no attacker), outside replay frames. The GM orders owner snapshots and emits one
  reliable chat announcement per wasted transition through `RaceWastedTracker`. The protocol requires matching
  clients, lobby and GM.
- **Spectator feedback.** `SpectatorRaceFeedback` follows the camera's car independently of the local driver's
  announcer, including after death. Target changes seed checkpoint/stunt baselines without playing old events.
  `PlayerState.CompletedStunt` retains the latest awarded combo and sequence after the live counters clear; predicted
  remote physics must not overwrite it. Watched progress owns checkpoint sounds and model glow while spectating.
- **Optional lag prediction.** Lobby race creation offers Lag prediction, off by default; the
  reserved `nfmw_lag_prediction` parameter reaches drivers and spectators. When enabled,
  `RemotePosePredictor` buffers remote snapshots. Wheel-based prediction allows up to 100 ms of
  transit plus 100 ms of jitter before holding the last predicted position; spectators
  use a 100 ms interpolation delay. Estimated snapshot age advances the presentation timeline;
  RTT-based clock estimates cannot distinguish asymmetric upstream and downstream delays.
  `RacePhase` applies the sampled pose to the car visual, not its gameplay state. The spectator
  camera, radar and target arrow follow that visual. `PhysicsController` skips remote drives;
  all pairs sample contact depth and resolve impacts on the same 21 Hz pass. Contact projects
  remote positions and wheels to the pre-drive tick without the visual easing offset. Only the
  local car takes the impulse and damage. A discontinuity clears
  the previous contact pose before physics runs.
  With prediction enabled, owners report impulses once per pair and collision tick, not mere
  wheel overlap. The local crash queue includes the remote car's horizontal impact sound even
  when the local car takes no recoil damage. The GM
  matches reports one-to-one within 48 ms and returns validated impact frames to both owners.
  Matched hits replace just that hit's predicted damage without repeating the shove or effects.
  Within 180 ms, a correction also adds the horizontal impulse difference at each wheel. The
  mean gets priority within one contact interval's grip; wheel differences can correct spin
  without adding a second shove. No rewind or repeated lift. Repairs invalidate earlier
  predictions. A missed impulse gets the full response. Contact projects each wheel's speed
  independently when the last two frames show steady acceleration: the struck axle can be
  slowing while the other accelerates. The predicted car turns from its post-hit wheel speeds
  until a newer owner frame takes over. While grounded it pulls those wheels toward the
  owner's rolling speed at grip rate; an airborne or lifted car keeps them. When a confirmed
  report replays no contact, its predicted damage and horizontal wheel impulses are removed
  instead of left on the car.
  `dotnet run --project tools/LagPredictionBenchmark` compares singleplayer, damage-only,
  mean impulse, per-wheel impulse, wheel speed projection and impact yaw with identical delays
  and losses (`-- --quick` for 79 ms only). `-- --scenario OffsetRear --seed 23 --trace`
  writes per-pass wheel pairs (car A:B), signed momenta, heading, velocity and damage to stderr;
  `-- --every-tick` adds non-pass ticks, and `-- --events` logs collision reports and apply outcomes.
  CSV reports both cars' mean horizontal position and velocity error in the first second after
  singleplayer contact, victim damage at tick 250, signed damage bias, outstanding local
  prediction reports/damage and damage excluding them, presentation error and lap outcomes.
  Summary means distinguish absolute damage error from signed bias and settled damage.
  Delay is end-to-end in 63 Hz ticks; -1 means 3–7 ticks with 2% state loss.
  The client deduplicates by encounter ID and local report before applying the historical
  impulse and damage at the next collision pass. Movement is still client-authoritative: these
  checks are not a substitute for server simulation. Clients, lobby and GM must update together.
  Sample once per physics tick, including catch-up ticks. Project X/Z from the owner's mean wheel
  velocity and ease out prediction errors, not the car's steady motion. After contact the remote
  wheels and displayed pose carry the solver's response until a post-impact capture replaces it;
  never write speculative impulses to the owner's gameplay state. Local cars and bots retain their
  normal simulation. An off race keeps the original path.
  Clock exchanges map each sender and receiver onto the GM's monotonic clock; state packets carry
  capture time and stream/reset sequences. Reconnect and car placement reset prediction without
  replaying an old pose. Built-in gamemodes register their `PhysicsController` with
  `BaseClientGamemode` so the host can disable remote speculative physics.
- **Departures.** ENet disconnect/timeout reasons reach clients through reliable `S2C_PlayerLeft` notices and race
  chat. Departed racers and their bots stay wasted, including after reconnect; fix hoops, pending repairs, resets
  and late owner state cannot revive them. Attach replays departed state silently alongside chat history.

| Gotcha | Rule |
|---|---|
| Rows are built once | a row from `Sx.For` never re-renders; anything that can change (highlight, selection) must be read inside a `Func` in a style/text slot, not captured as a local |
| Chat list keying | `LobbyChatLine` carries an `Id`; keyed by text, two identical lines collapse into one row |
| Status line | the connection text is only written when it changes, so a rejected-action notice is not wiped next frame |
| Membership actions | only the creator starts a race; a member leaves. The old port wired both to `StartRace`, so LEAVE launched a race. START RACE is only rendered for `CurrentSession.IsCreator` |
| Struct `FirstOrDefault` | a struct-valued lookup's default (`uint` → 0) is a real connection index/slot, so lookups that must distinguish "absent" need an explicit `T?` loop or a `.Any(...)` predicate — the GM's re-attach check and the lobby's duplicate-account check both had this |
| Roster order | `MatchGameplayInfo.Players` is keyed by **slot**, but the client gamemode addresses players by **array position**. Always build the array (and the id→index map) through `MatchGameplayInfo.InSlotOrder()`; a dictionary enumerates in no order, and building it as-is put each player in another player's slot, so relayed state landed on the wrong car and opponents never moved |
| Who is in the roster | `PlayerRegistry.ClientInfo` has an empty `Name` until the client authenticates, and `LobbyStateBroadcaster` skips connections that have not, so a half-open connection is not listed as a player |
| Names in the HUD | the sidebar, car markers, the arrow target and the announcer show `ClientSidePlayerInfo.PlayerName`, not `car.Stats.Name` — in a race every car can be the same model |
| Stage list | the create page renders `UiState.Lobby.CreateStages`, filled and filtered by `LobbyPhase` (`LobbyStageSelection`) — enumerate once when the page opens, never per frame. LOCAL lists only `MultiplayerContentPolicy.IsAcceptedStage` entries and accepts a typed archive id; ONLINE is an Enter-only archive search (`SearchStagesOnline`), not a filter of the LOCAL rows |
| Child collections | `Sx` flattens a nested `IEnumerable` child, but an unsupported child throws inside an effect — and the signal machinery swallows it, so the subtree silently fails to mount. Keep the flattened case covered (`SxRendererTests`) |
| WebSocket sends are serialized | a `WebSocket` allows one outstanding `SendAsync`; a second throws `InvalidOperationException` and that packet is lost. `WsClient` (server) and the client transport chain sends per connection, and the server's close is chained behind them so a refusal sent just before a disconnect still arrives |
| Archive outage vs rejection | `ArchiveClient.ValidateTokenAsync` returns `Unavailable` for anything it cannot read — HTML from a proxy, a bad charset, a timeout. Only `401` is `Rejected`, because only that may clear the player's saved token |

## Anti-cheat

Only stable `v*` releases carry a native guard module. It lives in the private `needforrewrite/nfmw-anticheat`
repository, which CI clones into the git-ignored `anticheat/`; its README covers building and testing. Everything
here builds and tests without it, using `NFMWorld.Library.Test/Anticheat/FakeGuard.cs`.

- **Contract** — `NFMWorld.Library/Anticheat/`. `AnticheatRuntime.Client`/`.Server` hold the module or
  `UnavailableAnticheat`. A server whose module loads is *verified*: it admits only clients of the same release. An
  official server without its module refuses to start unless `NFMW_ANTICHEAT=disabled`; every other server admits all
  builds. The guard raises effort, it does not prove honesty: anything that must hold against an attacker cannot rest on
  the build key alone, because every client contains it.
- **Flags** — only `GuardFlags.Blocking` may refuse anyone. The others are logged for staff, because OBS, antivirus and
  overlays trigger them. The flags are always inside the proven message.
- **Handshake** — a verified server answers `C2S_Handshake` with a challenge and sends a heartbeat every 5 s
  (`TransportSecurity.cs`). ENet game-master traffic is AES-GCM (`SecureChannel.cs`), keyed from the build key **and**
  the player's join token, which only travels over the lobby's TLS connection. Lobby ↔ game-master HTTP bodies always go
  through `SecureHttpBody`, dev included. A failed check or an undecryptable packet is fatal: no retry, no plaintext.
- **Ranked time trials** — each attempt, including R, gets its own run and seed from `POST /tt/run`. `StatVariation`
  shifts the car's `[AffectsGameplay] fix64` stats by up to ±0.01% from that seed, so inputs recorded on one run do not
  finish another (999 of 1000 measured playbacks failed). Apply it wherever a run is simulated: the player's car, the
  validator, and each ghost from *its own* replay's seed. Never apply it to the `Rad3d`; that would move its gameplay
  key. Replays from version 19 rank (`SavedTimeTrial.IsRanked`), so times from before anticheat are only listed as outdated.
- **Saved recordings** are sealed on disk by official builds. `Digest()` covers the plain bytes; the archive stores and
  serves them plain.
- **Masked stats** — `CarStats` numbers and `CarPhysics.Power`/`DamagePoints`/`Speed` are backed by `Masked<T>`. They are
  properties, so they cannot be passed by `ref`.
- **Hidden strings** — `Obfuscation.targets` runs Obfuscar on `NFMWorld`, `NFMWorld.Game` and `NFMWorld.Multiplayer.Base`
  between trimming and ReadyToRun when `NfmwOfficial=true` (desktop only). It hides strings and renames nothing:
  GlitchTip cannot translate Obfuscar's names, and scrambled ones would split issues per release. `ilverify` then fails
  the build on references to missing members. The three assemblies' `.pdb` files ship beside the game, because Obfuscar
  cannot embed them and crash reports take their line numbers from them.
- **Adding a member to a serialized type** — `SerializedLayoutTests` fails on duplicate `TightPackOrder` values.

## Wire protocol version

`Protocol.Version` (`NFMWorld.Library/Mad/Multiplayer/Protocol.cs`) is declared by every peer — lobby client,
game master client and, as an HTTP header, the lobby→GM API. Packets are TightPack structs with hardcoded
opcodes, so a mismatch does not fail to parse: it parses into fields that mean something else. Both sides
settle the number before anything else is exchanged.

- **Gameplay sockets** — `BaseMultiplayerClientTransport` sends `C2S_Handshake` on every transition to
  `Connected` (`Protocol.ClientHandshakeOpcode = 14`) and intercepts the reply
  (`ServerHandshakeOpcode = -12`) before it reaches `GetNewPackets`. `BaseMultiplayerServerTransport`
  handles the handshake itself and refuses every other opcode from a connection that has not declared one.
  A refusal is an `S2C_Handshake { Accepted = false, Error }` followed by a disconnect; the error names
  both versions so the player knows which side to update.
- **Refusal before close** — the answer must reach the peer, so each transport chains the close behind its
  sends: `WsClient.CloseAsync` continues the send task, ENet queues a deferred `DisconnectLater(0)` marker,
  and Steam closes with `linger: true`.
- **No answer means too old** — a build from before the handshake ignores the opcode, so the client re-sends
  three times at 5 s (`HandshakeRetryDelayMs`/`MaxHandshakeAttempts`), then reports
  `HandshakeError = "The server did not answer the game version handshake…"` and stops reconnecting.
- **Consumers gate on it** — `LobbyPhase` refuses to authenticate or act until `HandshakeAccepted` and pops
  with an "Update required" dialog on `HandshakeError`; `NetworkRaceHost` holds `C2S_RaceLoaded` and reports
  the refusal as a failed race start. Both are default interface members on `IMultiplayerClientTransport`
  (`HandshakeAccepted => true` for transports that never handshake).
- **Lobby→GM HTTP** — `GameMasterHttpClient` adds `Protocol.HeaderName` (`X-Nfmw-Protocol`) to every request;
  `NFMWorld.Server.Game/Program.cs` checks it **before reading the body** and answers `409` with
  `StatusDescription = "protocol N"`. `/race-ended` on the lobby validates the header the same way. The
  header is independent of the HMAC, which would still verify across revisions.
- **Index reuse** — a transport that reuses connection ids (ENet does) calls `ForgetConnection` wherever it
  raises `ClientDisconnected`, or the next peer inherits a handshake it never sent.
- **When to bump** — any packet layout, packet meaning, or opcode-table change. Adding a packet is only a
  bump if an older peer would keep acting on the conversation after failing to send its half of it.
- **Tests** — `ProtocolVersionTests` (in-process stubs) and `ProtocolVersionTransportTests` (real WebSocket:
  refusal received before the close, unversioned packet never reaching a handler, real client accepted and
  usable).

## Virtual File System (Maxine.VFS)

`TheVFS.VFS` (`NFMWorld.Library/TheVFS.cs`) is the single entry point; everything is a `VirtualFS` over `IPath`.

| Type | Role |
|---|---|
| `IPath` | Abstract path interface |
| `MemoryPath` | In-memory path implementation |
| `IoPath` | Wraps real filesystem paths (internal; `IPath.IoPath.Instance`) |
| `FallbackFileSystem` | Chains multiple `ReadOnlyFileSystem`s, trying each in order |
| `MemoryFileSystem`, `ZipFileSystem`, `HttpFileSystem`, `MountingFileSystem` | Other backends |

**Tested behaviours (`Maxine.Extensions/Maxine.VFS.Test`, MSTest):** `GetFullPath` resolves `..`; `Combine` handles
both Windows (`C:\...`) and Unix (`/...`) absolute override; normalization converts `\` to `/`;
`FallbackFileSystem` falls through on `FileNotFoundException` (`OpenRead`/`GetAttributes`) and
`DirectoryNotFoundException` (enumerate) while other IO exceptions propagate.

**Rules:** always normalize `\` to `/` in game and test code; replicate `Path.Combine`'s absolute-path semantics
exactly. Never read files with `System.IO` directly — the browser's MEMFS has nothing in it.

**Async:** the game-facing `VirtualFS` (`NFMWorld.PhysicsFS`, `TheVFS.VFS`) has `ReadAllBytesAsync` /
`ReadAllTextAsync` / `ReadAllLinesAsync` / `WriteAllBytesAtomicAsync` (all with `CancellationToken`) on top of the
existing `OpenReadAsync`, which is the only path that can serve the network mounts (`FetchFileSystem` refuses the
synchronous read where it must). Use them from async code (smilie loading, content preparation) instead of blocking
sync reads on a continuation thread; genuinely synchronous loaders (stage/car parsing on the game thread) keep the
sync forms. The async methods cannot take `out` parameters, hence tuple results where needed. `ContentCache.PrepareAsync`
publishes and re-reads prepared assets with async file IO for the same reason. In `Maxine.VFS`, the base
`ReadAllBytesAsync`/`ReadAllLinesAsync` now go through `OpenReadAsync` (they used to call the sync `OpenRead`, which
for `HttpFileSystem` is a sync-over-async block).

---

## FixedMath / Fixed-Point Math

`FixedMathSharp` (`FixedMathSharp/src/FixedMathSharp/`) provides fixed-point arithmetic for deterministic simulation:
`fix64`, `f64Vector3`, `Fixed4x4`, `DeterministicRandom`, etc. Fixed → float conversions are **lossy** by design:
never use `==` between fixed-point and float values, use epsilon tolerance in tests. A `FixedMathSharp` bump breaks
every dependent project — run all downstream tests.

**Recorded time trials replay through the fork's exact fixed-point bits, and upstream FixedMathSharp has drifted from
them.** Merging upstream (the 2026-12-04 bump) changed car stats, then trigonometry, rounding and normalisation by one
to a few raw units, which desynced every replay recorded before it (the leading Stretch time stopped re-simulating:
"did not finish within the tick limit") without any `SavedTimeTrial.CURRENT_VERSION` change. The fork therefore keeps
these, each commented `NFMW:` in `FixedMathSharp/src/`, and `Fixed64ForkParityTests` plus `Fix64ParsingTests` pin them:

|Fork behaviour|Upstream|
|---|---|
|`Parse`/`TryParse` go through `float` (`1.3` = `0x14ccccc00`)|exact via `decimal` (`0x14ccccccd`)|
|`Fixed64 *` rounds an exact tie up (half bit set → +1)|ties to even|
|`Fixed64 /` rounds an exact tie away from zero|ties to even|
|`HalfPi` `0x1921FB545`, `Rad2Deg` `0x394BB834C8`, `Deg2Rad` `0x477D1A9`, `Ln2` `0xB17217F8`; `RadToDeg`/`DegToRad` are a plain multiply|derived by division / `MultiplyDivide`|
|`Atan` (Taylor, stop below one raw unit), `Tan` (continued fraction), `Asin` Padé constants rounded|different series, thresholds and truncated constants|
|`Vector3d.GetMagnitude`/`GetNormalized` square, `Sqrt`, divide per component; `Midpoint` is `(a+b)*Half`|scaled/wide arithmetic, `FastDiv`|
|`(long)fix64` floors|truncates toward zero|

Ties are the trap: a differential run of random inputs misses them, because an exact tie needs trailing zero bits
(`odd raw * Half`, `raw / 2`), which physics produces constantly. Use structured inputs (powers of two, halves, whole
numbers) when comparing two builds. **When merging upstream, keep these.** The fork's own tests were rewritten to these
expectations (84 of them, each marked `// NFMW: ... Intentional`); a merged upstream test that asserts ties-to-even or
exact magnitude will fail the same way and should be changed the same way, not the source. The geometry layer is upstream's
and sits on these operators, so it is only close to its upstream behaviour (several tests now use an exact quarter-turn
quaternion because `SinPrecise`/`CosPrecise` are the fork's low-order versions); NFMW uses none of that layer.
`FromDecimal`, `MulPrecise`, `TryGetMagnitude` and the `Wide*` types are the exact routes. A run of the validator's
`tt-sim` against a downloaded replay (`/tt/replay/{id}`) and the stock catalog is the end-to-end check that a bump kept
replays valid. `SavedTimeTrial.CURRENT_VERSION` became 12 because of this restoration.

## Testing

- **Frameworks differ by project — match the one you're in:**
  - `NFMWorld.Library.Test` — **MSTest 4** (`[TestClass]`, `[TestMethod]`, `[DataRow]`, `Assert.AreEqual`). This is the
    project to extend for game/UI/HUD/plugin behaviour. Do not use NUnit APIs here.
  - `NFMWorld.Archive.Test` — **MSTest 4** as well. It boots the real archive through
    `WebApplicationFactory` against a throwaway SQLite file, so the endpoint pipeline and Razor pages are exercised as
    deployed; add archive behaviour tests here, not against mocks.
  - `HoleyDiver.UnitTest` — NUnit (`[Test]`, `[SetUp]`). Leave it NUnit.
  - `FixedMathSharp/tests/FixedMathSharp.Tests` and `Maxine.Extensions.Mathematics.Tests` — xUnit.
  - `Maxine.Extensions/Maxine.VFS.Test` — MSTest, but not in `nfm-world.slnx`; run it from its own folder.
- **Never delete a test.** If an interface changed, update the test to the new contract.
- **Don't run everything** when you touched one area: `NFMWorld.Library.Test` has plugin-loading and unload regression
  tests (`GamemodePluginUnloadTests`, `PluginSandboxTests`) that are slow and GC-sensitive.
- **Source-generated code is untracked build output** (`*/Generated/`, `GenerateCompilerGeneratedFiles` is on).
  After changing a generator, read the emitted `.g.cs` to confirm the shape; don't commit it, and don't rely on a clean
  build alone.

```csharp
[TestClass]
public class SomeTests
{
    [TestMethod]
    public void MethodName_Scenario_ExpectedBehavior()
    {
        var sut = new SystemUnderTest();
        var result = sut.DoThing();
        Assert.AreEqual(expected, result);
    }
}
```

### Phase lifecycle

`BasePhase.Enter()` calls `UiRenderer.ShowPhase(this)`; `Exit()` calls `HidePhase(this)`. Popped phases are queued and
disposed by `PhaseManager.FlushDisposals()` at end of frame (`WorldGame.Update`) — anything holding plugin objects must
be released there, before `PluginUnloadVerifier.Verify()`. There is no per-phase bridge to `Unregister()` any more.

---

## Polygon Triangulation (HoleyDiver)

`HoleyDiver/Program.cs` is the offline triangulator for non-planar n-gons with holes defined by self-intersecting
paths. **Two algorithms, and the default is LibTess**:

- `TriangulationAlgorithm.Libtess` (**default**) — GLU-style tessellation via **LibTessDotNet**: project to the
  best-fit plane, feed one contour, and let the tessellator handle self-intersections. An edge crossing has no source
  vertex, so the `combineCallback` snaps it to the heaviest-weight contributor.
- `TriangulationAlgorithm.Phyrexian` — the original pipeline: dedupe, `ExtractRegions` (mirrored-sequence hole
  detection, ported from a Python reference), reconstruct the outer boundary in path order, bridge-filter, then
  **Poly2Tri** constrained Delaunay, with an ear-cut fallback if Poly2Tri throws.

The choice is per polygon (`Rad3dPoly.TriangulationAlgorithm`, default `Libtess`), set by a `phyangulation` or
`libtess` line in the RAD file (`RadParser.cs`).

Both share `TryTriangulateSimple` (fast path for simple polygons) and the best-fit-plane projection with axis-aligned
fallback when the plane collapses.

**Phyrexian-path lessons (still valid if you touch it):**

**L1 — Convex hull destroys concave features. Never use it as an outer boundary replacement.** A Graham scan was
once used to "fix" incomplete outer boundaries and silently dropped concave indentations (a car rear panel's bottom
`(19,-43) (0,-45) (-19,-43)`). Reconstruct from the original path minus hole vertices, in path order
(`ComputeConvexHull` is still in the file but has no call sites — don't reintroduce one).

**L2 — `ExtractRegions` may return an incomplete outer boundary.** Rebuild `polyLines[0]` as
`initialPoly \ holeVertices`, preserving order and deduplicating.

**L3 — Filter bridge vertices out of hole definitions** or Poly2Tri sees duplicate constraints and fails/degenerates.

**L4 — Map `PolygonPoint` → unique index → `indexMap` → original index and reject any triangle with an unmappable
vertex**, or the triangle count goes non-integer.

**L5 — `ExtractRegions` is a direct port.** It tests all `(i,j)` pairs, walks forward from `i` and backward from `j`,
and requires `polyLines[0].Count >= 6`. Keep it a port.

**L6 — Poly2Tri handles hole winding itself.** Don't pre-reverse.

**L7 — Best-fit plane needs fallbacks**: covariance → Newell's method → `Vector3.UnitZ`; validate that no two 3D
points collapse to one 2D point.

**L8 — Do not add "safety" guards to the mirrored-sequence walker.** Extra bounds and `break` conditions diverged from
the reference and caused subtle mismatches. `k0` advances forward and `k1` backward; it terminates.

**L9 — The `le == 1` check is one-directional.** Only `AllPointsInPolygon(points0, pointsNew)` decides the swap; the
old `!newInsidePoly0` requirement was wrong. For `le > 1` the new region is always a hole.

**L10 — `CombineWithHoles` / `EarCutTriangulateSimple` are fallback-only** (Poly2Tri threw). Don't optimise them.

**L11 — Test polygons are embedded in `Main()`** (~28 vertices, one windshield-like case). Validate with
`dotnet run` and the printed `Plane normal` / `Regions Detected` / `Triangles` lines. The real coverage lives in
`HoleyDiver.UnitTest` (NUnit, 5 parameterised cases).

| Gotcha | Rule |
|---|---|
| Convex hull for outer boundary | **Never** — reconstruct from the original path minus hole vertices |
| Duplicate vertices | deduplicate at `1e-5` before region extraction |
| Bridge vertices in holes | filter out vertices that also appear in the outer polygon |
| Poly2Tri degenerate triangles | check `triIndices.Count == 3` before emitting |
| Hole marker convention | holes are prefixed with `-1` in the poly-lines list |
| Ear-cut fallback | only when Poly2Tri throws; filters by centroid-in-hole |
| Algorithm default | `Libtess`; `Phyrexian` is opt-in per RAD file |

---

## Agent working guidelines

### Before starting

- Identify the subsystem(s) involved and re-read the matching section above. If a doc or code comment mentions Luau,
  `data/uis/`, `LuaUiLibrary`, `NvgSharp`, `FNA`, `fxc.exe`, `.fxb`, or `Lua-CSharp`, it is stale — check the tree
  first. Current facts:
  - No `.luau` file is tracked outside the `luau/` upstream submodule. `NFMWorld.Library/data/` holds only
    `models/` and `stages/`; `bin/` still contains old `data/uis` and `preact-luau` copies from September builds.
    Old `LuaGamemode`/`LuaUiLibrary` doc comments in `ElStupidoAi.cs`, `Plugin.Plugins.targets`,
    `GameModes.cs`, `HudStateData.cs` and `ComponentChildCollection.cs` are leftovers (`LuaStateTextEndsAt` is a
    Unix-seconds marshalling property for `StateTextEndsAt` whose name outlived its consumer).
  - `NanoSvgSharp` was removed; SVG goes through Apos.Shapes (`ShapeSvg`, `IGraphics.LoadSvgImage`).
  - `NFMWorld.Reactor.Test` and `NFMWorld.Reactor.TestFixtures` are empty output folders with no project file.
  - `NFMWorld.FNA3D`, `NFMWorld.MojoShader` and `NFMWorld.ShaderSourceGen` are still in `nfm-world.slnx` but the game
    does not reference them; the FNA-style `*.g.cs` under `nfm-world/Generated/` are stale output.
  - `NFMW.GenerateSinCosTable`, `NFMWorld.GenerateHmacKey` and `NFMWorld.MsdfCache.Tool` are build/codegen tools.

### While working

1. **Todo list for multi-step tasks** — the codebase is large and losing track compounds errors.
2. **Verify generated output, not just build success.** After a generator or shader change, read the emitted file.
3. **Run the tests for the affected project** — not the whole suite (see Testing).
4. **Never delete a test.** Update it to the new contract.

### After completing

5. Tests green in affected projects.
6. If you introduced or significantly changed a subsystem, update the matching section here.

### Do NOT

- Use NUnit APIs in `NFMWorld.Library.Test` (MSTest), or MSTest APIs in `HoleyDiver.UnitTest` (NUnit).
- Rely on OS-native path separators in game or test code — use VFS normalization.
- Read game files with `System.IO` — go through `TheVFS.VFS`.
- Add a second asset-copy pipeline; extend `data\**\*`.
- Flatten MSBuild platform/RID conditionals without testing desktop and `browser-wasm`.

## Managed ENet

`NFMWorld.Multiplayer.ENet` replaces the native `ENet-CSharp` package with a managed port of its bundled enet fork
(nxrighthere/ENet-CSharp 2.4.8, `Source/Native/enet.h`). It keeps the wrapper's public surface (`ENet.Host`, `Peer`,
`Packet`, `Address`, `Event`, `Library`, `PacketFlags`, `EventType`, `PeerState`) and is wire-compatible with the
native library, so a managed peer interops with a native one in both directions.

- **What is ported** — host/peer/protocol state machines, connect/verify/ack handshake, reliable and unreliable
  channels, fragment reassembly (reliable and unreliable), unsequenced windows, timeouts/RTT/throttle, bandwidth
  limiting, CRC-64 checksum callback and broadcast. Compression is not in the fork and is not ported.
- **Fork specifics to keep when diffing against upstream enet** — `ENET_HOST_DEFAULT_MTU` is 1280, the sent-time
  header flag is bit 14 (compression and bit 15 are gone), `ENET_EVENT_TYPE_DISCONNECT_TIMEOUT` is the wrapper's
  `EventType.Timeout`, reliable commands with a payload live in `outgoingSendReliableCommands` (merged with
  `outgoingCommands` by `queueTime`), and timeouts reset `roundTripTimeout` from the current RTT instead of doubling.
- **Serialization is big-endian** (`ENetProtocol*` are `htons`/`htonl` fields); readers/writers live in
  `Protocol.cs`, and command sizes must stay in sync with the packed C structs.
- **Sockets** are `System.Net.Sockets`: servers bind dual-stack IPv6 with `DualMode`, clients bind an ephemeral
  port (ENet leaves them unbound, but .NET requires a local endpoint for `ReceiveFrom`), and IPv4 peers are stored
  normalized while destinations are mapped to IPv4-mapped IPv6.
- **Threading** is unchanged: one host per thread, `Service`/`Flush` drive send and receive; ENet state is not
  thread-safe.

---

## In-game archive integration

Added with the archive/content work; read this before touching content loading, the archive or the editors.

- **Typed radpack loading** — `RadpackReader` (`NFMWorld.Library/Radpack/`) is the only reader game code
  uses. It validates the header kind against the payload union (`AssetKinds` maps archive kinds:
  `Stage` ↔ `Track`, `StagePiece` ↔ `TrackPiece`) and applies `RadpackLimits`. `BackendGameSparker`
  keeps separate car/stage-piece caches; `dynamic_models` stays the car-only manual cache.
  `LoadModelDirectory` rejects a wrong-kind file instead of parsing it as another asset.
- **Gamemode packages** — `RadpackType.GamemodePackage` / `RadpackGamemode` append new tags; old tags
  never change. `PluginAssembly.Load(id, dllPath, packagePath)` prefers a loose DLL and unwraps a
  package only when no DLL exists. Downloadable packages require `PluginPolicy.Supported`; the
  browser's unsandboxed path is only for shipped DLLs.
- **Archive API** — `/assets/search` is keyset paged (`after`, stable id order, `nextCursor`); types
  are validated and kind names come from `AssetKinds`. `/assets/meta/{hash}` feeds eligibility.
  Visibility is two rules (`AssetCatalog`): `Servable()` (reviewed, not taken down) is what anyone can
  fetch by hash (`/assets/{hash}`, its metadata, race leases, campaign references), and `Listed()` adds
  `IsPublic` for everything that enumerates or ranks. Never use `Servable()` where a response reveals a
  hash the caller did not send. Eligibility additionally requires
  `IsValidated`. Legacy `.rad` uploads are validated out of process (`validator rad`), cannot claim
  Stage, and old rows are not trusted for multiplayer.
- **Asset hashtags** — descriptions retain their text; Unicode `#tags` are extracted on save and
  exposed as `tags` in asset metadata. Existing rows are backfilled at startup. Asset-name searches
  also match tags case-insensitively, with or without the leading `#`; ordinary description text is
  not searched.
- **Stock content** — `StockCatalog` builds deterministic packages from an explicit shipped root with
  fixed metadata (`UnixEpoch`, no description). The Archive imports the validator's stock cars and
  stages into a separate `StockAssets` catalog for curated lists. A stock list entry pins the
  package hash, and the import moves it to the new one when a stock car or stage changes; an upload
  entry references its numeric asset ID. Only uploads consume asset IDs.
  For a replay using a local stock identity, `stock:<hash>` still asks the validator to verify the
  canonical hash against its shipped files.
- **Stage browsing** — `StageSelectView` has LOCAL/ONLINE sources. Local options come from
  `MenuPreferences.GetStages`, labelled by `MenuPreferences.GetStageNames`, which reads each stage's
  `name(...)` line without parsing the stage (packed stages keep their file name). The content
  header carries the *selected* stage's name, so `StageSelectPhase` draws no title over the preview
  (it used to, and it collided with the header). Online options
  come from `ArchiveContentClient.SearchAsync(..., "Stage", ...)`
  and carry `archive/<hash>` ids. Choosing an archive option prepares it with
  `ContentCache.PrepareAsync(..., AssetKind.Stage, ...)` before `LoadStage`, and RACE waits for that
  prepare. The lobby's create page uses the same compact selector over
  `UiState.Lobby.CreateStages`, so it offers both sources: LOCAL is the accepted shipped stages,
  ONLINE searches the archive and carries the author; a typed archive id is still accepted.
  An online search that starts with `@` is a creator filter, e.g. `@ACV`, handled by the archive's
  `/assets/search` (`author=`) rather than the client, so the stage, car and stage-part searches all
  get it from the one box.
- **Content cache** — `ContentCache.Mount()` is called before `ArchiveMount`; prepared assets only
  appear after hash verification and typed decode, through a temp-file rename. Synchronous loaders
  read `archive/<sha256>` from the mount; `PrepareAsync` coalesces duplicate downloads and a corrupt
  cached file is deleted and refetched. Its id arguments take **either** a bare hash or the canonical
  `archive/<sha256>` reference (`ContentHashes.TryResolve`), because search results, the garage, the
  stage picker and the `PreparedContent` entries on the wire all carry the reference form — passing
  one through unchanged is correct, and slicing off the prefix first is not needed. Desktop caches to
  disk at `<LocalApplicationData>/NFMWorld/cache/archive` (`%LOCALAPPDATA%`, `~/Library/Application
  Support` or `~/.local/share`), not under the working directory, which varies by launch method and
  may be read-only; the write root is only a fallback when that folder is not writable. Each write
  uses its own temporary name, so a game and a game master under one account can fetch the same
  asset at once. Browser persistence is the VFS write root (`/tmp/nfmw` in MEMFS), snapshot-synced to
  IndexedDB by the browser head (see **Browser saves** under Boot payload).
- **Multiplayer policy** — `MultiplayerContentPolicy` accepts shipped car ids and canonical
  `archive/<hash>` only; `user/` and local paths are refused. The lobby applies it to identities and
  session creation, and the game master applies it again before constructing any stage.
- **Preparation before a race** — `RequiredArchiveContent` lists the stage and each distinct archive
  car. The lobby freezes the roster, sends `S2C_PrepareContent` (nonce) to every member and calls the
  game master's `/prepare-content` with the stage at the same time; members answer `C2S_ContentReady`
  and only then is the race created. A stale nonce, a selection change, a leave/disconnect, a refusal
  or the two-minute deadline calls the start off and restores the session. The game master builds no
  cars, so it is asked for them only when the gamemode hands cars out and has to compare their stats;
  its download has its own HTTP timeout and never consumes the
  create-race window. Bots never acknowledge. A late spectator is not in that handshake: it downloads
  any missing asset itself and the race phase is pushed when the download finishes, so it never delays
  the racers.
- **Publishing** — `ArchivePublisher` packages a snapshot of the live editor document (never a
  reread of the file) and uploads it with `AccountManager`'s bearer session, or writes a local
  radpack with `ExportLocal*`. Both editors show the account's matching uploads and let the author set
  name, description and visibility. A failure leaves the document, its dirty flag and its history alone. Packaging failures
  are returned as messages rather than thrown, because the callers are fire-and-forget UI actions.
- **A published car is checked as a car** — `CarModelValidator` (`NFMWorld.Library/Mad/Rad/`) is the
  one rule, run by `ArchivePublisher.PublishModelAsync` before packaging and by the validator's
  `radpack`/`rad` commands before the archive stores it, so a hand-crafted upload cannot bypass it.
  Its structural half is `HasWheelsAndGeometry` (four wheels for the physics' contact set, polygons
  to draw) — the garage's `BackendCar.IsDrivable` delegates to it. The rest covers what nothing else
  checks: every stat defined (`CarStats.InvalidStat`, the silent form of `Validate`), the divisors
  the physics divides by positive (Simag, Grip, Swits[2], Powerloss), no negative or wrapping
  magnitudes, finite vertices, and triangle indices inside their own polygon. The same check runs on
  `ContentCache.TryDecode`, so a client refuses to cache a car it could not drive. Every shipped car
  passes (`CarModelValidatorTests.EveryShippedCar_IsPublishable`), and `powerloss`/`maxmag` at
  `int.MaxValue` are legitimate ("no drag", "never breaks") — only `fix64` stats are magnitude-capped.
- **Packed stage music** — editor exports/publications include both referenced soundtracks in a
  `RadpackTrackWithMusic` payload. The reader attaches these bytes to `StageLoader.EmbeddedMusic`
  for stream playback; it does not extract files or overwrite `data/music`. Canonical stock and
  replay packages keep the existing track format. Publishing checks the Archive's upload limit;
  oversized packages re-encode tracks to Opus at 64 kbps, then 32 kbps if needed, without changing
  the editor document or local files. New music-bearing packages need an updated Archive validator;
  existing packages must be re-exported to acquire missing music.
- **Time trials** — the client notifies `IClientCallbacks.TimeTrialCompleted` once per completed run
  (never for simulation), `TimeTrialSubmissions` writes the recording and a TightPack sidecar before
  network work, and `TimeTrialUploader` retries from the replay browser. The upload is the replay file only: the
  archive derives the stage and car **gameplay keys** from the data the recording embeds (`validator tt-keys`),
  resolves a server-owned asset with that key and simulates against *that* asset (`tt-sim` takes both paths) —
  never against the embedded copies, which a replay could rig. `GET /tt/replays` lists every valid
  replay (public, keyset-paged by id like `/assets/search`, optional `query` over stage, car and
  driver); `ArchiveReplayClient` reads it and fetches `/tt/replay/{id}`. `GET /tt/replay/{id}` and
  the browse list are public because they carry only a username, a stage/car name and a time.
- **Recording file format** — `SavedTimeTrial.ToBytes` writes `NFMWTT3\0`, the unpacked length and one zstd frame of
  `RecordedFrames`, then the recording without its frames, then its cosmetics. Older files are bare deflate and stay
  readable; the marker tells them apart, so the change needed no `CURRENT_VERSION` bump and times stay ranked. A new
  `CarFrame` member has to be added to `RecordedFrame` too (`EveryFieldOfAFrameSurvivesStorage`), and any change there
  needs a new marker. `Zstd` uses .NET's API, except in the browser, where that throws: `NFMWorld.Browser.Zstd.targets`
  links the runtime pack's `libzstd.a`. Deploy the archive and its validator before clients that write this format.
- **Replay persistence** — Time Trial transfers the finished `SavedTimeTrial` to the host and stops
  recording into it. `TimeTrialUploader` serializes it once on `SerialWorkQueue`, atomically saves
  the best run and queue files, then uploads independently of that local queue. Capture the account
  before dispatching; workers must not read UI signals or use a later login's token. Browser scans
  run in the background and apply results on `GameThreadContext`. Desktop shutdown drains local
  writes only; an unavailable archive must not delay the next save or shutdown.
- **Replay viewer** — `ReplayBrowserPhase` reads bounded recordings and lists published replays
  from the archive (LOCAL/ONLINE tabs, paged, a manual UPLOAD for recordings still owed);
  `ReplayViewerPhase` applies recorded `CarFrame`s directly (no physics, gamemode, save or upload),
  uses the embedded `StageLoader`/`Rad3d` when present, and drives `RaceCameraDirector` itself.
  Frames are snapshots, not resumable checkpoints. Both views are overlays — the browser is a
  centred panel, the viewer a top-centre band — so neither hides the scene behind it. A frame
  carries `CameraAngles` (`Cxz`/`StaticXz`) and `WheelAngle`/`TurningWheelAngle`; `ApplyToCar`
  writes them to the car (no runtime wheel-angle derivation). `CarFrame.BitFlags` is
  `GenerateType.VersionTolerant` and serializes only `Values` — its bool properties are
  `[TightPackIgnore]` views over the bitfield — so new bits never change the schema. `CarFrame`
  itself is a sequential snapshot (header 15 since wheel angles were added); recordings written
  with the old 13-member layout and its sequential 18- or 19-member BitFlags are converted once
  on load by `TimeTrialFormatMigration` (`SavedTimeTrial.Load` rewrites local files in place;
  migrated frames get zero wheel angles). The `PlayerState` wire layout changed with both steps:
  bump `Protocol.Version` for multiplayer. A physics-only change bumps
  `SavedTimeTrial.CURRENT_VERSION` and raises `OLDEST_RANKED_VERSION` to it: older recordings
  still play from their frames, but `SavedTimeTrial.IsOutdated` marks them — a warning in the
  browser rows and the viewer band, no UPLOAD. The archive validator refuses non-current uploads;
  rows already stored at an older `ReplayVersion` stay in `/tt/replays` and `/tt/replay/{id}` but
  are excluded from `/tt/leaderboard`, listed under "Outdated replays" on `/leaderboards`, and
  replaced by the player's next current-version upload regardless of time.
- **Online race replays** — Settings → Game → Record online races is on by default.
  Driving or watching an online race saves a local `data/replays/*.racereplay`, shown beside time trials
  under REPLAYS → LOCAL. Race replays never enter the submission queue or upload to the Archive.
  Click a racer or use Up/Down in playback to switch perspective; the usual scrub, speed and camera
  controls apply. `RaceReplayRecorder` records the client's presented positions every three ticks,
  along with damage, repairs, crashes, destructible pieces and the closing-wall clock. Published
  stages retain their immutable archive reference; other stages and the cars are embedded. Official
  builds seal the body like time trials. Recordings shorter than five seconds are discarded; an hour
  ends recording. The `race-replay.json` scene harness exercises an online race through saving,
  browsing and playback; its `lagPrediction` flag selects either presentation path.
- **Sx visual harness** — run `dotnet run --project NFMWorld -- --backend=d3d11 --sx-harness=NFMWorld/UiHarness/stage-editor-menu.json`
  from the repo root. It mounts the actual editor Sx tree with the real Apos/font renderer, sends
  direct UI events (never OS input), renders offscreen, and writes PNGs plus measured node/hover JSON
  to the script's `output` folder. The script supports named-target or pixel `click`/`hover`, `text`,
  `key` (with an optional `"ctrl": true`), `scroll`, `capture`, `assert-hover`, `assert-visible`,
  `assert-aligned`, and `assert-vertical-scroll` (the target must have scrollable content); a `click`
  takes `"button": "secondary"` for the right-click paths. `view` selects
  `stage-editor` (default), `model-editor`, `garage`, `stage-select`, `stage-select-local` (the shipped
  stages with their real `name(...)` labels), `stage-select-compact` (the compact selector in a plain
  dialog), `stage-select-preview` (the live preview overlay with a `desc()` briefing floating over it), `text-input` (a dialog with one `TextInput`, for the editing shortcuts and its right-click
  menu — the harness installs an in-memory clipboard, since it never runs `WorldGame.Initialize`),
  `text-area` (a `TextArea` holding more lines than it shows, for its menu and scroll behaviour),
  (a `model-editor` script takes `modelTab`, `modelSource` with `.rad` text and `selectedPolygons`),
  `code-editor` with `"language": "stage"|"rad"` (the `CodeEditor` over a shipped file;
  `code-editor-stage.json`/`code-editor-rad.json`; `key` and `click` steps take `ctrl`, `shift`, `alt`),
  `lobby-room` (the room's players rail, games table and room chat), `lobby-match` (a created game's
  slot grid, status and match chat), `lobby-match-live` (live order in the status panel plus the Stage
  hover preview/rules popovers), `lobby-match-finished` (final placings and the close countdown), and
  `lobby-create` (the full-area create page over the shipped
  stage list; its script switches LOCAL→ONLINE→pick→LOCAL, and the ONLINE rows are a fixed fixture set
  because the archive search is network work),
  `race-hud` (`skin`, `worldMeters`, `timeTrial`, `chat` and `paused` in the script set it up), `race-results`, `time-trial`,
  `free-play`, `quick-select`, `replay-browser`, `replay-viewer` or `replay-camera`
  (applies recorded headings through `RaceCameraDirector` and prints the resulting camera).
  `my-content.json` drives MY CONTENT: its rows are a fixed fixture (the archive is network work) and its
  script opens the page, the rename dialog and the delete prompt; `main-menu-workshop.json` asserts the WORKSHOP
  page carries the MY CONTENT row (main-menu rows are named `Main menu item <label>`).
  `--sx-scale=1.25` repeats at a different UI scale.
  By default this is a UI-only fixture: no gameplay, network, audio, populated stage or scene rendering; writes
  go to an output-local sandbox. In a worktree, where `.git` is a file, captures go to that worktree's git directory.
- **3D scenes in the harness** — `"scene": true` (`WorldGame.SxHarness.Scene.cs`) puts the real editor phase on the
  phase stack, ticks and draws it, and sends input through `GameSparker` as the game loop does, still inside the
  process. Use it for anything in the viewport; `stage-editor-scene.json`, `stage-editor-tools-scene.json` and
  `model-editor-scene.json` are the examples. The size must be 1280x720. `stageSource` opens a stage from text,
  `files` writes files into the sandbox.
  - A step points with `target`, `label` (visible text; fails when it cannot be clicked), `piece` (a spot that picks
    it), `polygon`, `world`, or `screen` (a `Vector2` field), plus `shiftBy`. `drag` takes `to` or `by`; `button` is
    `primary`, `secondary` or `middle`.
  - `waste` (scene only) sets a slot's car to full damage, e.g. to see a gamemode's wasted or undead state.
  - `assert-state`/`wait-state` read private members by path (`ActiveTab.ScenePieces[^1].Position.X`) and check
    `value`, `not`, `contains`, `min`, `max`; `remember` with `same`/`changed` compares two moments, and `print-state`
    shows a value while writing a script. `assert-diff` counts pixels changed since a named capture, `assert-file`
    reads the sandbox, and `dialog` answers the next OS file dialog.
  - Music plays at volume zero. Check that a new assertion fails without the change it covers.
- The harness is headless: its window is created hidden and never presented, so it can run while the machine is in use.
  Inspect captures with `view_image` and assertions before reporting
  visual fixes. Menu rows must be keyed by menu identity (`Sx.For`), not constructed in a reactive
  slot that accidentally subscribes to their hover signals and replaces them on every hover.
- **Generate stage** — File → Generate stage builds a seeded stock-piece circuit through
  `NFMWorld.Library/Mad/StageGeneration/StageGenerator` and opens it as a new unsaved editor tab.
  The original tab is not replaced; Save writes the generated draft into `data/stages/user`.
  The same C# seed and options reproduce the circuit; Python prototype seeds need not match.
  The `stage-editor-generate.json` scene harness exercises the draft flow.
- **Stage editor UI** — the Sx tree lives in `StageEditorPhase.Sx.cs` and mirrors values through
  `_uiRevision`; the controller/history/camera code is unchanged. Panels are absolutely positioned so
  the viewport is the only non-UI area (`WantsMouse` must stay false over it); its measured
  `LayoutBorderPosition/Size` drive scissor, picking and gizmos. Part thumbnails are render targets
  wrapped with `TheGraphics.G.WrapTexture`; `_previewRevision` remounts the image slot when one
  finishes. Hierarchy rows are one `Sx.For` list (borders header, walls, group headers, pieces):
  press-and-drag reorders pieces or groups and moves pieces between groups, and right-click opens the
  context menu (`ContextMenuOverlay`), which is state-driven rather than a native popup. A drag
  tracks `_hierDropRow` plus `_hierDropAbove` (pointer in the row's top/bottom half) and draws an
  insertion line at that edge; the half decides insert-before vs insert-after in `ReorderPieces` and
  the `ReorderGroup` index. Pressing a row that is already part of a multi-selection drags the whole
  selection as one block (`ReorderPieces` / `MovePiecesToGroup` keep its order). Dropping on a group
  header is a membership move, shown as a row highlight instead; wall/border rows are never drop
  targets. Group membership is file order: `#editor_group(Name)` starts a block and
  `#editor_ungrouped` ends it — without that marker ungrouped pieces written after the last group
  were read back into it, which is what made a group swallow the rest of the stage. Load maps group
  pieces by a single cursor over `ScenePieces` (value matching collapsed identical pieces), and
  undo prunes ids that no longer exist so a re-used id cannot inherit an old group. Saving and
  publishing both serialize `BuildStageText()`; publishing parses that snapshot and never writes the
  working document. The parts library's ONLINE category searches the archive for public stage parts
  (`StageEditorPhase.OnlineParts.cs`): pressing a result downloads it through `ContentCache`, adds it
  to `_availableParts` under its `archive/<sha256>` reference and starts placement, so the saved line
  is the reference. `BackendGameSparker.GetStagePart` renames an archive piece to that reference —
  the package itself carries the author's local path — and `StageLoader.ReferencedArchiveModels`
  lets the editor and `ClientStage` prepare a stage's referenced parts before parsing, because a
  part is resolved synchronously. A published stage is self-contained either way: `StageLoader.pieces`
  serializes the resolved `Rad3d`s. The model editor publishes CAR or STAGE PART according to the tab's model type.
- **Starting Grid tab** — `StageEditorPhase.StartingGrid.cs` owns the per-race-size position table,
  `StartingGridViewport.cs` draws each slot as a 2000-Tornado ghost and reuses the stage gizmo. A click picks a car
  (or the whole grid with **Move whole grid**), and the gizmo/body drag writes all six
  `xstart`/`ystart`/`zstart`/`xzstart`/`xystart`/`zystart` lines for that race size through
  `StageCode.WriteStarts` (materialising any values inherited from a fallback layout); undo/redo keeps one
  history per stage tab and treats grid moves as their own snapshot.
- **phy/ds stage-format parity** — the remaining phy-addons directives are parsed by `StageLoader`:
  - **Spawn overrides** — `xstart`/`zstart`/`ystart`/`xzstart`/`xystart`/`zystart`, plus ds-addons'
    `angle` (yaw), are kept in `Starts` with the player count they were written for. An exact count
    wins; with no exact layout the smallest larger one is used, or the largest when every layout is
    smaller, and a slot past that layout's values keeps the stock grid on that axis. `startheight` is
    a wildcard for every car. `BackendStage.GetStartTransform(index, playerCount)` resolves them
    (later lines win), and every gamemode spawns through `BackendCar.PlaceAt(start)`. Its Y is the
    spawn *plane*: `PlaceAt` subtracts the car's `GroundAt`, assigns `Rotation`, and seeds the
    physics' own pitch/roll (`Pzy`/`Pxy`) from it. Assigning `Rotation` alone leaves those at zero,
    so the first physics step flattens an authored tilt; with them seeded, physics runs normally
    from the authored pose and the ground fit takes over on later ticks.
  - **`pulsegrnd(a,b,c)`** — the ground and ground-polygon colours scale by `a + b·sin(t·c)` once per
    original tick. The meshes are baked, so the factor reaches `Ground`/`GroundPolys` as the `Tint`
    uniform in `Ground.fx`, and `World.GroundColor` is scaled for the `CGround` polys (which read it
    per draw). The renderer keeps the un-pulsed pair; the editor calls
    `RefreshGroundPulseBase()` after changing ground colours, or the pulse rescales the old pair.
  - **`flameColor1/2/3(r,g,b)` + `flameSnapDiv`** — `World.FlameOuter`/`FlameInner`/`FlameEmber` and
    `FlameSnapDiv`; `Flames` scales each channel by its own divisor (stock 4/3/2, not one shared
    value). `flameColor3` tints the pre-fire embers, which phy hardcodes.
  - **`deathzone(x,y,z,radius,height,damage,interval,fire,particles[,r,g,b])`** — a cylindrical
    hazard. `Y` is the floor height and `Height` reaches upward from it; `CarPhysics` applies
    `Damage` every `interval` simulation ticks while a car is inside, and a high enough damage
    value is lethal. `fire` selects the permanent burning visual, `particles` sets its flame
    count, and the optional RGB overrides the stage's flame palette for that zone (the inner
    colour is derived by lightening it). The visual reuses the same `DeathFlameGeometry` triangles
    and stable anchors as a wasted car, rebuilt at phy's 21 Hz flame rate, plus the soft ground
    discs. The stage editor's TRIGGERS tab arms mouse placement; the inspector edits position,
    radius, height, damage, interval, fire, particles and colour, and the zone appears in the
    hierarchy. `StageCode` writes the directive for both the editor and the code view.
  - **`campspot(id,checkpoint,x,z,areaX,areaZ,areaRadius)`** — ours, not phy's: where an AI told to use `id` (its
    `camp` setting) waits once the player has crossed `checkpoint` gates in total, until the player enters the area.
    Spots sharing an id are one driver's tour, in file order. TRIGGERS places it with two clicks (spot, then area) and
    both ends have a gizmo (`StageEditorPhase.CampSpots.cs`). It is `[NoGameplayEffect]` because time trials have no AI.
  - **`fset`/`fchk`** — phy's float-compat ordering: the *absolute* height is index 3 and the angle
    index 4, where `set`/`chk` put the angle first and offset the height from the ground plane.
  - **`pile(seed,w,h,x,z)`** — a procedural pile. `StagePileBuilder` ports phy's seeded blob
    into a `Rad3d` (five planes, five sloped collision boxes); `URandom(seed)` is the Java LCG, so
    every peer builds the same shape. Pile placements keep the seed/size so the editor writes
    `pile(...)` back rather than a `set` for a model that does not exist. The editor's SCENERY tab
    arms mouse placement with a PILE button; the inspector edits seed/width/height, and the piece
    is still an ordinary placeable object, so move/delete it through the hierarchy.
  - **`desc()`** — the stage briefing. Both of phy's spellings are read (`desc(index,text)` sets one
    line, `desc(text)` sets all of them, split on the `\n`/`\r` escapes a stage file uses) and the
    five-line limit is kept. `StageSelectPhase` publishes the loaded stage's lines to
    `StageSelectState.DescriptionLines`; `StageSelectView.Preview` floats them over the course in
    `Stage floating description` (no panel, so the stage stays the backdrop) and the phase bobs it.
    The editor writes the briefing back as one `desc(...)` line.
  - **Ground polys** — `Environment.BuildPolys` seeds the mottled ground from the stage path
    and ground colours, not the piece count, and ignores pile-owned `ShapeRoad` boxes. Adding
    pieces or piles therefore no longer reshuffles the ground pattern, and a pile does not push
    the cells aside. The editor rebuilds with the wall-derived bounds the saved stage will use.
  - **Converging walls** — the PvP `walls` option (off, 1–10 minutes) drives `ClosingWalls`:
    phy's shrink curve, the 60/30/10/0-second announcements and out-of-bounds damage in `CarPhysics`.
    The collision quadtree is built once, so the moving boundaries are appended per query in
    `RetrievePointCollidables`; the wall *pieces* move as `StageObject` positions, which the renderer
    re-reads every tick, which is what makes the visuals follow.

- **Bottom dock tabs** — `StageEditorPhase.Properties.cs`. The dock the parts library lives in is
  tabbed: PARTS plus STAGE/ATMOSPHERE/GROUND/SCENERY/MUSIC/PHYSICS/TRIGGERS. The property tabs
  edit the `StageEditorTab` fields live (no apply button) and `BuildStageText` writes every one of
  them: `nlaps`, the spawn overrides, `pulsegrnd`, the flame palette, `deathzone` hazards, `campspot`s, the
  `soundtrack*` group, `density`, `lightson`/`lightdir`, `aerial`, `mountaincoverage` and the
  phy-addons physics directives. Anything the tabs do not expose stays in
  `PreservedDirectives` (`_preservedDirectivePrefixes`), so a save never drops it — remove a prefix
  from that list when a tab starts writing the directive. SCENERY also owns the procedural PILES
  placement button; piles stay out of the PARTS library because their mesh is generated, not a
  shipped part. TRIGGERS owns the DEATH ZONE placement button. Both special entities place with the
  same mouse flow as a part, select in the viewport/hierarchy, and edit in the inspector rather than
  the dock. MUSIC picks a track from a dropdown over
  `data/music` (VFS enumeration) and previews through `GameSparker.CurrentMusic`; the preview is
  disposed (and the previous track restored) on tab switch, tab close and phase exit. IMPORT uses
  SDL's native picker (`SdlFileDialog` in `NFMWorld.Platform.SDL3`, which marshals the UTF-8 filter
  list and hops the result back to the main thread) and copies the chosen files into
  `data/music/custom/`; `soundtrack()` splits on `,`/`)`, so those characters are stripped from
  imported names.
  Environment colours are **baked into vertex buffers** (`Sky`, `Ground`, `GroundPolys`, clouds,
  mountains read `World.*` and `.Snap(World.Snap)` in their constructors), so a colour edit must
  rebuild the affected object — `RecreateSky`/`RecreateGround`/`RecreatePolys`/`RecreateScenery`/
  `RecreateEnvironment` in `StageEditorPhase.Scene.cs`, each disposing the object it replaces.
  Fog/cloud tint only reaches the sky and cloud meshes, so those edits rebuild those two.
- **Piece identity** — `StageObject.Rad` is immutable and `ClientStageRenderer` keys its visual
  cache by **object instance** (`StageObjectVisualComparer`), so swapping a part or pasting a
  duplicate must replace the `StageObject` itself (`StagePieceInstance.ReplaceObject`) and the
  matching `Stage.Pieces` slot; changing only `PiecePlacement.Object` updates the hierarchy label
  and nothing else. Ctrl+V offsets by the copied pieces' footprint, not one grid cell — copies that
  land inside the originals have their surfaces culled by the coplanar resolver and look missing.
  The parts grid needs enough vertical room that the second tile row (and its label, the part users
  click) is inside the scroller's clip, or those presses are rejected.
- **Piece variants** (`StagePaint.cs`) — a placement line ends in `@nodetail` (its `detail()` polygons are hidden) and
  `@paint=…`; each gives the piece a copy of the model with `PaintSource` pointing at the original. A published stage
  stores the resolved copy. `Rad3dPoly.Detail` is not serialized, because that would change every stock package hash, so
  a part downloaded from the Archive has no detail to hide.
- **Placing copies** (`StageEditorPhase.Carry.cs`) — Ctrl+V carries the copy under the cursor, Ctrl+Shift+V pastes in
  place. Test `IsPlacingPieces`, not `PendingPart`, to ask whether something is being placed; `CancelPlacement()` ends
  every viewport tool. `PendingCopies()` feeds both the ghost and the click, mirrored copies included. Models cannot be
  flipped, so `StageMirror` finds the part and quarter turn that look most like the reflection.
- **Prefabs** are placement lines in `data/cfg/stage-prefabs/*.txt`, not under `data/stages`, which stage discovery
  scans. The colour palettes in PIECE COLORS (`StageEditorTab.Prefabs`, `#editor_prefab`) are something else.
  Favourite parts are in `data/cfg/stage-editor.json`.
- **Driving order** (Edit > Set driving order, `StageRouteOrder`) — computer drivers follow file order and the file
  follows hierarchy groups, so applying it moves the picked pieces into a first group named `Driving order`.
- **`soundtrackloop(start,end)`** — seconds in the original track, before any tempo change; the remaster ignores it.
  `ISeekableMusic.SetLoop` applies it in both audio backends.
- **Model editor edits rewrite the source text** through `RadPolygonSource` and reparse. Block n is `Mesh.Polys[n]`
  only while the text is what was last parsed, so check the block count before editing by index. A `<p>` without
  `c(..)` takes the colour above it: use `WithExplicitColors` before moving, deleting or recolouring blocks.
  `RadParseException.LineNumber` is what the error dialog's GO TO LINE uses.
- **Attachment points** (`ModelEditor.Attachments.cs`, stage pieces only) — the ATTACHMENTS edit mode shows and edits
  `atp`/`atline`. `RadAttachment` numbers the points first and then the lines. Their values ignore the model's scale
  lines, unlike every other coordinate in the file.
- **Test drive** — `StageEditorPhase.TestDrive.cs`. The TEST DRIVE tab picks Solo / With AI cars
  (`FreePlayRoster.Create`, shared with the main menu's free play) and pushes a `GaragePhase` in
  `PhaseManager.Groups.Event` for the tab's **saved** stage (`user/<StageFileName>`); `CarSelected`
  replaces the group with a local `nfmm/pvp` `RacePhase`, and `RacePhase.Exited` pops the group
  back to the editor. Unsaved edits prompt first (`SAVE & DRIVE` / `CANCEL`), because both the
  garage and the race load the file by name. Pushing the garage calls `Exit()` on the editor, so
  `_preserveTabsOnExit` makes `Exit` keep the tabs and walls; `Enter` clears it and re-applies the
  tab's World values (the race's copy of the stage ran `World.ResetValues`).
