# wasm-opt buys ~5% on the browser, and cross-tab timing is invalid here

`NFMWorld.Browser.csproj` sets `WasmRunWasmOpt=true`. Binaryen `-O2` rewrites only the composite
R2R image (`PublishReadyToRunComposite=true` means all app code is in that one file; the other 143
`.wasm` are framework stubs, so **1 stamp of 144 is correct**, not a failure).

Measured on a 7-car race (`mp/evil_clown`, WebGPU, 1600x900):

| | no-opt | wasm-opt |
|---|---|---|
| composite | 58,927,072 B | 56,175,508 B (-4.7%) |
| tick min | 2.600 ms | 2.450 ms (-5.8%) |
| tick p1 | 2.725 ms | 2.600 ms (-4.6%) |
| tick p10 | 3.025 ms | 2.875 ms (-5.0%) |

The gain tracks the code-size reduction almost exactly (icache), so it is real but small: ~0.1 ms
on a ~2 ms frame. The earlier attribution of the ~1.2–1.45 ms floor to UI/layout was not
isolated by those experiments. Direct phase instrumentation on 2026-12-11 found layout plus
post-layout around 0.01 ms/frame on Introductory Stage; scene rendering and UI painting were
much larger. Do not use the old floor as evidence for a Yoga dirty-check optimization.

## Why browser tick timing is so easy to get wrong

Three traps, each of which produced a confident wrong answer first:

- **Cross-tab A/B is invalid.** Two tabs in one browser get unequal rAF cadence (measured 8.4 ms vs
  4.2 ms), and they share the host CPU. Measure one tab at a time and alternate.
- **`IsFixedTimeStep` is false** (`NFMWorld/WorldGame.cs`, the `Tick` overload), so each frame
  consumes *real* elapsed time. rAF cadence therefore changes the work done per frame, and a
  paused-vs-driving comparison is not simulation-vs-nothing.
- **p50 is noise under host load.** Discord/Firefox/Edge were enough to swing the same binary from
  1.2 ms to 3.8 ms. Use `min`/`p1`/`p10`, which are preemption-free; those agreed to within 0.5%
  across rounds while p50 did not.

Drive it with a synchronous hook in the **publish** output's `main.js` (gitignored, so no repo
change, but re-apply after every publish), paused race, one call per sample:

```js
globalThis.__bench = (n) => {
    const d = new Array(n);
    for (let i = 0; i < n; i++) {
        const a = performance.now();
        exports.NFMWorld.Browser.Program.Tick();
        d[i] = performance.now() - a;
    }
    return d;
};
```

Compare code sizes against a **clean** no-opt publish. An incremental publish dir keeps stale
fingerprinted composites, and reading the wrong one made an earlier run report the optimized image
as *smaller* than its baseline.

## Opt-in phase capture

Publish the browser normally, open `?profile=1`, then run in its developer console:

```js
nfmwProfile.start(600);
// After 600 normal animation frames:
console.log(nfmwProfile.report());
```

`FrameProfile` (`NFMWorld.Library.Base/FrameProfile.cs`) captures bounded main-thread CPU
timings, call counts and managed allocation deltas. It makes no extra simulation ticks, does
not log per frame, and stops automatically. Its disabled path allocates nothing. Scope data
is inclusive: AI and Physics are inside Simulation; Layout/PostLayout/UiPaint are inside
UiRender. `Physics` specifically measures PhysicsController after its AI loop; modes that
drive cars directly (Time Trial) include that work in Simulation, not Physics.

Divide a phase's total time by its call count for per-call cost. A mean per render frame is
not a per-simulation-tick number: this browser runs about 240 animation frames/sec but the
simulation remains at 63 ticks/sec. Browser clock quantization makes small per-frame samples
coarse, so use aggregates.

The local profiler validation used Edge headless with the real `lovelace` WebGPU adapter,
1576×808, one active tab, Release CoreCLR composite R2R, `WasmRunWasmOpt=false` for instrumented
iteration. This is CPU timing, not GPU completion time or a desktop/browser speed ratio.
The first headful browser was `document.hidden` despite bring-to-front and produced an idle
profile; reject such captures rather than interpreting them as fast frames.

### First CPU investigation (2026-12-11)

The first 600-frame seven-car Introductory Stage capture averaged 4.00 ms/frame:
Scene 2.39 ms, UiRender 0.68 ms, ShapeFlush 0.48 ms, Simulation 0.33 ms.
There were 165 simulation ticks and 990 AI calls, so AI averaged 0.58 ms for all six bots
per simulation tick, not 0.16 ms/tick (the latter is per render frame). Layout and PostLayout
together averaged 0.01 ms/frame. Solo Time Trial averaged 1.75 ms/frame, with 0.91 ms Scene,
0.44 ms UiRender and 0.24 ms ShapeFlush. These are scenario observations, not a controlled
same-scene AI-on/off comparison; cars, camera, HUD and elapsed simulation work differ.

A separate 8-second DevTools CPU capture sampled about 1.06 seconds in browser `writeBuffer`
and 0.16 seconds in `InterpExecMethod` self time. Interpreter helpers and host calls are not
included in that self-time figure. Compiled managed functions in the composite have only
`wasm-function[index]` names, limiting managed-method attribution.

Separate temporary WebGPU prototype counters over 240 normal frames found roughly 295
queue `writeBuffer` calls, 252 draws and 48 render passes per frame. Counter wrappers were
removed afterward and were not enabled during phase timing or CPU sampling.

Concrete next candidates, not claimed speedups:
- `WebGpuCommandBuffer.Draw` uploads one uniform block with `Uniforms.Write` per draw. Gather
  unique regions in a retained CPU ring, then queue one upload per backing GPU buffer before
  submission. Preserve old backing buffers on growth and distinct regions for different draws.
- `WebGpuCommandBuffer.UpdateBuffer` ends the current render pass for every recorded buffer
  copy. Hoisting compatible streaming updates before passes could reduce pass churn, but must
  preserve read/write ordering; simply replacing the copies with immediate queue writes is wrong.
- Plugins really are interpreted: loose DLLs in `data.boot.zip` are rewritten by CasCore and
  loaded from streams, outside the composite. This matters, but AI did not dominate the measured
  CPU frame. Disabling the sandbox is not a valid production performance fix.

### Allocation attribution

The allocation-enabled capture found 529,020 managed bytes/frame initially, then 1,777,731
bytes/frame in a later running-race window. In the latter, ShapeFlush alone allocated
1,575,871 bytes/frame (89%); Scene 92,960, UiRender 100,189, Simulation 7,230 and AI 2,425.
The changing working set makes one absolute allocation figure misleading; the phase attribution
is the useful result. A file labelled `paused-allocation.csv` was rejected as a pause comparison
because it still recorded AI and physics calls.

Before the fix, `GlyphAtlas.Sync` created and filled a fresh byte array for every dirty
float-atlas row run, including uploads with a live command buffer. `MsdfAtlas.Sync` did
the same for RGBA8 rows. ShapeFlush allocation concentration was measured;
the exact fraction due to each allocation site is not yet isolated.

### Why the float atlas keeps changing

The finished-race surface still submitted 480 RGBA32F buffer-to-texture copies over 240
frames, totalling 695,336,960 bytes: about 2.90 MB/frame. This was a later, separate window
from the allocation captures, so do not equate its byte count with their allocation totals.

Before the fix, each immediate filled-path call created new identities:
`AposGraphics.FillPolygon` → `BeginPath` → `ShapeBatch.BeginShapePath` created a builder;
`Fill` finished it into a new ShapePath; `ShapePath.Bake` cached only on that instance.
`GlyphTable.Resolve` keys on BakedGlyph identity, so repeated equivalent immediate paths
were new residents, copied into Band/Curve and marked dirty. `TexelArena.Mark` widens one
dirty interval from the first changed texel to the last, including untouched rows between.
This is a concrete churn path, not proof that every measured upload came from one HUD widget.

Prefer retained local-space paths with draw transforms for repeated icons/arrows. Genuinely
changing simple polygons should not require new long-lived glyph identities every frame.
Avoid an unbounded cache of screen-space geometry. Borrowing arena spans removes redundant
managed copies, but fixing path residency/dirty-region churn is needed to remove upload work.

### Targeted fixes

Live glyph and MSDF atlas uploads borrow their arena spans; only deferred uploads own copies.
`ShapeBatch` keeps a bounded 64-entry cache of structurally equal filled outlines, so repeated
immediate paths reuse the same baked glyph and atlas residency. Exact geometry is compared;
changing geometry still bakes. WebGPU stages each draw's uniforms in a retained CPU ring and
uploads once per used backing buffer immediately before submit, including buffers replaced by
mid-frame growth. Abandonment discards pending writes.

On the same browser/adapter and stage, a seven-car post-change capture averaged 177,582
managed bytes/frame, including 522 in ShapeFlush; an earlier running-race window measured
1,777,731 and 1,575,871 respectively. A separate 240-frame capture counted about 75
`writeBuffer` calls/frame versus about 295 previously; draws and camera differed, so these
are directional observations, not controlled speedup ratios. The post-change GPU capture
included 75,268,096 bytes of float-atlas transfers over 240 frames. Time varied with scene
and bots; no desktop/browser FPS comparison was performed.

`NFMWorld.Graphics.WebGPU.Smoke` validates per-draw uniforms, ring growth and abandoned-growth
recovery. Its bundle validation independently reported PolyBasic's fragment location 5 missing
from the vertex output; the targeted uniform and ring checks passed.

### Scene pass fragmentation

A 240-frame WebGPU trace of the seven-car Introductory Stage recorded 19,185 render
passes and 18,010 buffer-to-buffer copies. Of the copies, 17,234 targeted 384-byte
vertex buffers, the capacity of a four-instance `RenderQueue` group. Copies closed an
active pass 17,906 times; tracing wrappers add overhead, so these counts are more useful
than their timings.

`RenderQueue.Flush` prepares all its private instance buffers before executing that pass's
sorted immediate and instanced draws. This groups copies together without changing draw
order. It must remain per flush: one group can have different data in shadow and main
passes, and a later pass's copy must not overwrite data before an earlier pass's draw.
Immediate render elements own their own uploads, whose draw/update ordering is unchanged.
`RenderQueueTests.SameGroupReuploadsDifferentPassDataAndShrinkingCounts` covers cross-pass
data, and the five queue tests pass.

`ScenePrepare`, `ShadowCollect`, `ShadowFlush`, `MainCollect` and `MainFlush` in
`FrameProfile` split the existing Scene CPU scope; they are nested/inclusive, not extra
frame time. They measure CPU command recording, not GPU completion.

The same browser and stage after this change recorded 2,453 render passes over 240 frames
(10.2/frame versus 79.9 before) while recording 80,619 indexed draws versus 80,168 before.
Buffer-copy calls stayed high (17,476 versus 18,010) but were grouped instead of breaking
the pass. Separate unwrapped 600-frame samples averaged 3.49 ms/frame versus 3.79 ms before,
with Scene 2.06 versus 2.34 ms. Bot rosters and motion differed, so the timing is directional
rather than a controlled speedup. The visual race capture showed the cars and HUD.

### Mesh uniform submission

`MeshMainSubmit` and its nested `ShadowBindings` profiler scopes time main-pass submesh
submission and shadow binding respectively. They run once per submesh and add measurement
overhead; scope times are not GPU execution. In one 600-frame seven-car baseline there were
70 calls/frame: `MeshMainSubmit` 0.642 ms/frame and `ShadowBindings` 0.169 ms/frame with
18,200 allocated bytes/frame. The scopes overlap and must not be added.

The renderer resolves shadow uniform and texture slots once per shader program alongside
the generated parameter packs (`Effects`/`ShadowMapParameters`) rather than scanning
reflection and allocating captured local-function state per draw. It continues reading the
live camera matrices, shadow maps and cascade count; the GL shadow-sample V flip stays per
draw. WebGPU pipelines also preclassify reflected matrix offsets once, preserving the first
reflected entry when offsets alias, rather than scanning every uniform for every write.

In a subsequent instrumented 600-frame seven-car capture on the same adapter/stage,
`MeshMainSubmit` averaged 0.211 ms/frame over 67.1 calls/frame and allocated zero;
`ShadowBindings` averaged 0.066 ms/frame and allocated zero. The earlier baseline averaged
0.642/0.169 ms and allocated 46,200/18,200 bytes respectively (the binding scope is nested).
Whole-frame means were 2.33 versus 3.62 ms. Bot rosters, camera movement, draw counts and
host load differed, and 0.1-ms browser clock quantization affects these short scopes, so
these are directional observations, not a controlled speedup or desktop comparison.
The WebGPU matrix/independent-draw checks passed; a separate command-recording proof checked
slot mapping, order, origin flip, cascade counting (including negative) and live shadow maps.

### Large stages: MASSIVE (archive asset 357)

MASSIVE is stage hash `09a857740b75343e88353ff91d0d22d05adb5e84e61fb03efa2e709898e5db91`.
Its full-head preview exposed costs the small race fixture hid: a moving-camera sample
spent 5.66 ms/frame in Scene, including 1.16 ms preparing transforms and 1.36 ms collecting
draws. A separate 240-frame call trace recorded roughly 3,200 indexed draws/frame.
This preview has no bots or race HUD; it is not the user's 400-native/112-web race benchmark.

For repeatable comparison, the profiling driver selected the existing seeded thumbnail
camera before boot, but kept the normal continuous frame loop. Only the temporary driver's
intercepted `main.js` selected that mode; production boot behavior is unchanged. Resolution
was 1576×808 on the Lovelace WebGPU adapter, with local publishes using
`WasmRunWasmOpt=false`. Start captures only after stage meshes have appeared.

- `RenderQueue.IsVisible` retains the view-frustum/distance tests and additionally rejects
  shadow instances outside the active cascade's snapped light frustum. The extra one-unit
  radius covers mesh radii rounded down to integers. `Mesh.SubmitRenderables` tests once
  before all submeshes/lines, not once per queued element; children and checkpoint overlays
  still take their own paths.
- `Transform` retains stationary local matrices, comparing exact positions and unwrapped
  angle degrees. Moving poses still interpolate every render. Parent identity and world
  matrix versions invalidate composed matrices, including moving parents and reparenting.
- `GameObject` indexes its `IReadOnlyList` children instead of allocating interface
  enumerators for every stage object in preparation, collection and simulation.
- WebGPU retains one device-owned CPU uniform scratch array. Its current logical block size,
  not array capacity, bounds writes and ring uploads. Size changes and new command buffers
  still zero the active block. Cascade culling exposed frequent Poly/Line pipeline alternation;
  allocating a new block on each size switch otherwise raised MainFlush to 323 KB/frame.

The fixed-camera baseline captured 574 main mesh submissions/frame, 10.84 ms/frame CPU,
1.22 ms ScenePrepare, 1.74 ms combined collection, and 2.96 ms ShadowFlush.
Its loaded 240-frame trace recorded exactly 2,622 indexed draws/frame.
CPU scopes are inclusive and add profiling overhead; call-trace timing is not frame timing.
The six queue tests and five transform cases pass, covering cascade boundary intersections,
main-pass eligibility, interpolation, direct edits, angle wrapping and parent changes.

A separate optional `timestamp-query` probe captured 122 completed frames at about
0.22 ms/frame summed GPU render-pass time (quantized timestamps; copies and queue waiting
excluded). These are not CPU trace timestamps or end-to-end frame timings.
Focused real-GPU checks passed for scratch size changes, logical bounds, zeroing unwritten
uniforms in the same and next frames, independent draws, transpose, ring growth and abandoned
command buffers. The unrelated existing PolyBasic full-smoke shader-interface failure was
not rerun.

Final 600-frame CPU capture: mean 5.81 ms/frame, p95 7.90 ms, ScenePrepare 0.285 ms,
combined collection 1.00 ms, ShadowFlush 0.138 ms, MainFlush 3.78 ms. Allocation fell from
119,346 to 1,373 bytes/frame (Scene 104,112 → 288), with the same 574 main mesh
submissions/frame. The 240-frame call trace fell from 2,622 to 911 indexed draws/frame;
GPU render-pass time stayed approximately 0.22–0.23 ms. Main-pass submission is now the
dominant remaining CPU scope. This is roughly 46% less instrumented CPU time in the
matched preview, not a measured improvement to the user's race FPS.

Final screenshot comparison changed 205 of 1,273,408 pixels; changes greater than eight
channel values were confined to tiny background details at y=66–136, with none in the
foreground. Evidence: `scratch/massive-fixed-before.csv`, `massive-final.csv`,
`massive-fixed-before-loaded-gpu.json`, `massive-final-calls.json`,
`massive-gpu-before-time-fixed.json`, `massive-gpu-after-time.json`, and the corresponding
before/final PNGs. The browser publish and focused GPU proof passed. Temporary driver and
proof sources were removed; capture artifacts remain.

