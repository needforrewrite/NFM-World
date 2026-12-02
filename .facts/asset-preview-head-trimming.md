---
name: asset-preview-head-trimming
description: "How NFMWorld.Browser.Preview got to ~6.9 MB gzip, the method that found each cut (the ILLink dependency dump), and the traps in it."
metadata:
  node_type: memory
  type: reference
---

`NFMWorld.Browser.Preview` (deployed at `/preview/`) is the CoreCLR browser head cut down to one radpack.
Per-cut table: its `README.md`. This file keeps what is not obvious from the code.

* **Compile-time gates beat trimmer hopes.** After the first working build the linked set was
  ~9 MB of IL; every further cut was a *named reference from a method the preview still reaches*, not
  the trimmer failing. `GameSparker`, `DevConsole`, `ContentCacheMaintenance.Update`,
  `BaseStageRenderingPhase.LoadStageMusic`, `ClientStage.CreateAsync` and `GameThreadContext` were each
  one line away from NAudio, the HTTP client, the car thumbnail renderer and the JetBrains profiler.
* **How to find them**: `-p:PublishReadyToRun=false "-p:_ExtraTrimmerArgs=--dump-dependencies"` writes
  `obj/Release/net12.0/linked/linker-dependencies.xml` (~140 MB, `<edge b= e=/>`, nodes labelled
  `Method:`/`TypeDef:`/`Module:`). Load it into a reverse map and BFS from the node you did not expect
  back to `Assembly:NFMWorld.Browser.Preview`. Two things lie: shortest paths go through
  `IDisposable.Dispose`, `IAsyncStateMachine.MoveNext` and `Stream.Read` (virtual-dispatch artefacts - skip
  those nodes), and the graph is keyed by type *name*, so `System.SR` of CoreLib and of System.Text.Json
  look like one node. It re-runs only when the ILLink inputs change, so delete
  `obj/Release/net12.0/linked` to force it.
* **A trimmer cannot drop a shader form `Create()` names.** Apos.Shapes was 3.1 MB of IL because each
  generated bundle assigned all five source forms into one record; the data is deflated, so gzip does not
  help. Fixed in the generator (`webGpuBrowserOnly`), not in the trimmer. Bundles went 1.73 MB -> 0.37 MB
  of C#; the full flavour is byte-identical to before.
* **`OperatingSystem.IsBrowser()` is not folded by the trimmer.** For a switch a shared library must
  honour, use a `[FeatureSwitchDefinition]` property tested *directly in the `if`* plus
  `<RuntimeHostConfigurationOption Trim="true">` in the head (`FeatureSwitches.ProfilerHooks`).
* **The P/Invoke table is the export list.** `callhelpers-pinvoke.cpp` references `SDL_*` and `nfmw_*`
  directly, so the full head's 100-line `-Wl,--export=` list is only a superset; dropping it saved 13 KB.
* **An XML comment cannot contain `--`**: a note about `--export` in the csproj failed project load with
  MSB4025 and a position, not a reason.
* **Static web assets are globbed at evaluation.** A zip produced by a target on a clean checkout is not
  in them; copy it into `$(PublishDir)wwwroot` after `Publish`.
* **Browser WebGPU testing**: omp's default headless browser is WebKit and has no `navigator.gpu`. Open the
  tab with `app: "chromium"` and `--enable-unsafe-webgpu --enable-features=Vulkan,WebGPU --use-angle=swiftshader`;
  the adapter then reports the real GPU. `performance.mark`s in `main.js` (`nfmw:runtime+device`,
  `nfmw:assets`, `nfmw:booted`) time the boot; on localhost they only show warm-cache cost.
* A parallel earlier attempt compiled this with NativeAOT-LLVM (68 MB wasm after wasm-opt; stashed). The
  CoreCLR head with these cuts is 12 MB composite + 3.2 MB runtime.
