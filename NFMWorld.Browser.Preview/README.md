# NFMWorld.Browser.Preview

The browser build cut down to the one thing the archive's 3D frame does: download a radpack and show
it, a stage under the flyover camera or a model under an orbit camera. Deployed beside the full game
at `/preview/` (`web.yml` collects it into `site/preview`), and what `Archive__GamePreviewUrl` points
the archive's asset pages at.

```
dotnet publish NFMWorld.Browser.Preview/NFMWorld.Browser.Preview.csproj -c Release -p:NfmwBrowser=true -p:NfmwPreview=true
```

The nightly SDK and `wasm-tools` workload are the same as for `NFMWorld.Browser` (see AGENTS.md).
Both properties are required and global: `NfmwBrowser` picks the browser ImGui package at restore,
`NfmwPreview` defines `NFMW_PREVIEW` in the game project and selects the browser-only shader flavour.
Add `-p:WasmRunWasmOpt=false` for fast local iteration. Output: `bin/Release/net12.0/publish/wwwroot`.

It takes the same query as the full page (`?hash=&preview=&archive=`), plus `?preview=timetrial&replay=<id>` for a time-trial recording, which downloads `/tt/replay/{id}` and plays it back in `ReplayViewerPhase`, and `?preview=cosmetic&hash=<car>&item=<kind;colours;value>` for a car wearing one unsaved item (the archive's item form), answers the same `postMessage`
protocol (`{type:'preview'}` in, `{type:'ready'}` out) and keeps the runtime alive across swaps. It
also implements the archive's thumbnail modes, which the full head owns and this one borrows the two
scripts for: `&thumbnail=1` answers `thumbnail-ready` and one `thumbnail` per frame request, and
`&thumbnail-editor=1` (a `preview=stage` frame) answers the `stage-editor-*` messages. Both modes need
to be framed, since they drive the phase by hand instead of the normal loop.

## What is not in it, and what removes it

|Cut|How|
|---|---|
|Every renderer but WebGPU (WebGL shim, ANGLE/GL/D3D11 backends, desktop wgpu)|`#if NFMW_PREVIEW` around the renderer arms in `WorldGame`; no GL native archive is linked. A page without WebGPU **redirects to `../index.html`** with the same query, so previews still work there, through the full build|
|Menus, dev console, settings UI, editors, garage, lobby, HUD|`#if NFMW_PREVIEW` at the roots that named them (`GameSparker`, `DevConsole`, `WorldGame`). The trimmer cannot drop what a reachable method still names|
|ImGui|not created; `cimgui` is not linked|
|Audio and music|`NullSoundClip`/`NullMusic` answer the backend; `LoadStageMusic` and `SpatialAudio` are compiled out, which takes the decoders (NAudio, NLayer, FLAC) with them. No `data.music.zip`, no `audio.js`, no `http.js`|
|Plugins, the CasCore sandbox, TightPack plugin formatters|no linker descriptors: `PluginTypes.linker.xml` and `PluginSandbox.linker.xml` root `NFMWorld.Library` and the framework surface wholesale, and this head imports neither|
|`HttpClient`|the page fetches (see below); nothing here names `System.Net.Http`. What linked the client in was `ContentCache`: it is not mounted (`LoadForPreview(mountContentCache: false)`) and `ClientStage.CreateAsync` skips its download branches, which a preview never takes (it always has the stage in hand)|
|Config parsing|`LoadConfigValues` is not called, which was the only path into `CameraPresetJsonContext`|
|Non-WebGPU shader text|`NfmwPreview` makes the shader compiler emit only the browser's WGSL (`CSharpBundleEmitter` `webGpuBrowserOnly`). The other forms are four fifths of every bundle, are already deflated so they do not compress again, and a trimmer cannot remove them because the bundle's `Create()` names them all|
|Fonts, images, sounds, stock models|`pack_preview_data.py` is an **allowlist** (`error.rad`, `NotoSans-Regular` + its baked atlas). `AposGraphics` maps every font family onto that one font under `NFMW_PREVIEW`. 1.07 MB instead of the game's boot archive|
|Profiler hooks|`FeatureSwitches.ProfilerHooks` is a `FeatureSwitchDefinition` the head sets false; the trimmer folds it and drops `JetBrains.*`|
|Debug info, symbol map, `System.Resources` text, EventSource, debugger support, UTF-7, binary formatter, invariant time zone|project properties|

Everything is built for size: `-Oz` for the native link, `--Os` for crossgen2, `-Oz` for the Binaryen
passes over both the composite image and `dotnet.native.wasm` (`WasmOptConfigurationFlags`). Startup
cost was preferred over throughput; the preview is one scene.

## How a page boots

`main.js` starts everything that does not depend on anything else at once: `dotnet.create()`, the
WebGPU adapter and device, `data.boot.zip`, **and the asset itself** (when `?archive=` is present). The
fetch bridge (`PreviewFetch`, `[JSImport("start","fetch.js")]` / `[JSExport] Complete`) hands the game
the response the page already has, so the radpack arrives while the runtime is still loading. The game
checks the hash itself (`ArchivePreviewPhase.DownloadVerifiedAsync`).

## Measured

Clean publish, `_framework` only (the SDK writes `.gz` and `.br` beside each file; GitHub Pages serves
gzip):

|Part|raw|gzip|brotli|
|---|---|---|---|
|ReadyToRun composite|9.63 MB|2.83 MB|1.83 MB|
|`dotnet.native.wasm`|3.24 MB|1.2 MB|0.9 MB|
|`System.Private.CoreLib` (IL)|2.05 MB|0.77 MB|0.61 MB|
|`Apos.Shapes.NFMW` (IL, shader text)|0.83 MB|0.74 MB|0.67 MB|
|everything in `_framework` (73 files)|19.1 MB|6.9 MB|5.1 MB|
|`data.boot.zip`|1.07 MB|||

For scale, the full build's live site measured 17.7 MB gzip for its composite alone and 13.8 MB for
`dotnet.native.wasm` (`.facts/github-pages-hosting-for-the-browser-build.md`), plus a 15 MB boot archive.

## Finding what is still in

Publish with `-p:PublishReadyToRun=false "-p:_ExtraTrimmerArgs=--dump-dependencies"` and read
`obj/Release/net12.0/linked/linker-dependencies.xml` (140 MB). Walk it backwards from a type you did not
expect: the shortest path to a root is usually the reason, but `IDisposable.Dispose`,
`IAsyncStateMachine.MoveNext` and `Stream.Read` appear on paths as virtual-dispatch artefacts, so look
for a *direct* reference from game code instead. That is how every row above was found.

## Traps

* **The game project compiles twice** - once for the full head and once with `NFMW_PREVIEW`. They share
  `nfm-world/obj`, so alternating builds recompile it; `web.yml` publishes the full head first.
* **The shader stamp has three flavours** (`wgsl`, `nowgsl`, `preview`). The task deletes the others
  when it writes one, otherwise a tree last built for the preview would keep honouring a stale full
  stamp and compile a full build against browser-only bundles.
* **Static web assets are globbed at evaluation**, before `pack_preview_data.py` has produced the zip on a
  clean checkout, so the zip is copied into the publish layout by `CopyPreviewDataToPublish` instead.
