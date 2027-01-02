# Mesh draw counts and pass uniforms

Measured 2027-01-01 with the Sx harness (`local-race`, seven cars, 1280x720, Release) and a temporary counter in
`RenderQueue.Flush`. The player's car never moved, so each row is one view from the start line.

Stage draws in the main pass. "Shared" is what would be left if every trimmed copy of a part still shared its mesh.

| Stage | Draws | Instances | Draws with one instance | Shared |
|---|---|---|---|---|
| nfm1/1 | 18 | 80 | 6 | 18 |
| nfm1/8 | 38 | 115 | 21 | 32 |
| nfm2/8 | 57 | 265 | 32 | 36 |
| nfm2/16 | 54 | 219 | 22 | 50 |
| mp/evil_clown | 45 | 197 | 19 | 39 |
| mp/fair_ground | 112 | 285 | 86 | 50 |
| mp/space_walk | 160 | 407 | 136 | 35 |
| MASSIVE (asset 357) | 396 | 748 | 361 | 70 |

Cars add about 84 draws on every stage, more than the stage itself on most stock ones. All stage draws fall into four
or five materials. So geometry chunking only pays on overlap-heavy stages, and there only for the meshes
`ClientStageRenderer.ResolveSurfaceOverlaps` made unique.

Main-pass flush, CPU ms, median of two interleaved runs each, before and after moving the shared values into
`PassUniforms`:

| Backend | nfm1/1 | space_walk | MASSIVE |
|---|---|---|---|
| D3D11 | 0.45 → 0.17 | 1.30 → 0.41 | 1.47 → 0.31 |
| WebGPU (desktop) | 0.20 → 0.17 | 0.64 → 0.35 | 0.72 → 0.39 |
| Desktop GL | 0.75 → 0.28 | 2.13 → 0.66 | 2.65 → 0.97 |
| ANGLE | no change (six runs) | 12.5 → 4.6 | 19.3 → 5.4 |

Part of the D3D11 and GL gain is `UniformBlockLayout`: those backends searched the whole uniform list on every
`SetUniform`. WebGPU already had a table.

Browser, MASSIVE in the stage preview at 1280x720, headless Chromium on an RTX 4070 SUPER. Means of three fresh tabs per
build, each profiled for the same 8 s after loading, builds alternated:

| API | Main-pass flush ms | Frame CPU ms | fps |
|---|---|---|---|
| WebGPU | 4.0 → 3.1 | 6.7 → 5.8 | 144 → 159 |
| WebGL2 | 25.6 → 8.4 | 29.2 → 11.1 | 23 → 87 |

The preview camera orbits, so compare equal time windows, not equal frame counts: a slower build spends the same number
of frames looking at a different part of the stage.

## Ground fillrate

The ground is a plane under two layers of overlapping octagons, and each used to be shaded in full. Distance culling
does not help fillrate: over 90% of the octagon pixels are within 5000 units of a chase camera. D3D11 pipeline
statistics at 1280x720 from the start line, and GPU time on an RTX 4070 SUPER (median; noisy, and no iGPU was measured):

| Stage | Pixels shaded | Triangles | GPU µs |
|---|---|---|---|
| nfm1/1 | 1.30M → 0.61M | 14.7k → 11.9k | 47 → 42 |
| nfm2/8 | 1.69M → 0.65M | 2.3k → 2.3k | 33 → 21 |
| nfm2/16 | 0.97M → 0.68M | 58k → 32k | 54 → 39 |
| mp/space_walk | 1.79M → 0.64M | 96k → 69k | 80 → 88 |

Drawing solid faces, clouds and mountains before the ground, with the ground skipping their stencil-marked pixels, takes
the whole main pass from 2.11M to 1.61M shaded pixels on nfm1/1, 2.22M to 1.72M on nfm2/16 and 2.22M to 1.71M on
mp/space_walk (nfm2/8 unchanged at 1.68M). GPU time on the 4070: nfm2/8 40 → 31 µs, nfm2/16 179 → 157, space_walk
159 → 105, nfm1/1 123 → 159 (slower on that card; the CPU draw ordering changed too). Non-flat stages now use the same ordering: terrain writes depth first, faces after it, ground polys after faces, sky
last. Transparent water still draws after the sky and does not mark stencil. Draped sculpted ground polys use the
clip-free `GroundDrape.fx`, which lets early stencil and depth rejection work: on the terraform probe stage (a 13x13
hill of `terrain(...)` rows) the ground-polys bucket fell from 1.27M to 137k PS invocations, image-identical, and the
sky bucket went from 904k (full screen, sky first) to 262k. Water and ocean probe stages: sky 904k -> 300k, ground
(terrain/land/seabed) unchanged, transparent water 137k on the ocean stage. Deterministic editor camera on the water
and ocean stages: sky 191,520 -> 170,520. Flat and terrain editor captures are pixel-identical old vs new; water/ocean
differ only in animated water pixels (max delta 5).

Drawing the sky after the ground (and only over stencil-uncovered pixels) takes the whole main pass from 1.62M to
1.00M shaded pixels on nfm1/1, 1.72M to 1.01M on nfm2/8, 1.69M to 1.04M on nfm2/16 and 1.72M to 1.04M on
mp/space_walk, with GPU time 80→69, 48→39, 71→71 and 63→55 µs on the 4070. The scene must clear to
`Sky.BackgroundColor` itself (detect it on `ClientStageRenderer.sky`; the sky is not a `Scene.Objects` entry) and sky
and star pipelines test stencil bit 0 instead of depth. Stencil bits: bit 0 cleared by
every solid face, cloud, mountain and ground draw; bit 1 cleared by car faces only and tested by dust, skids, fix
flares and hazard fire, which used to be drawn under the cars. Clear stencil to 255 and compare against 0, because
WebGPU ignores the reference value.

## Traps

An unused uniform block stays in the SPIR-V. The shader compiler leaves it out of the reflection (`UniformBlock.IsUsed`)
and, for GLSL, has to be told to leave it out of the source (`DropUnusedVariables`). Otherwise WebGL2 rejects every draw
of that program, which cost all shadows there while desktop GL drivers showed them. `GlShaderProgram` now throws when
the two disagree. Check shadows in a race with cars in the browser too: an editor view without them proves nothing.

WebGPU bind groups are cached by view and sampler address, and the native library reuses freed addresses. The cache is
therefore also keyed on `ReleasedResources`; without that, replacing a texture (car thumbnails) now and then drew with
the destroyed one, which lost a frame in the browser and aborted the process with wgpu-native.
