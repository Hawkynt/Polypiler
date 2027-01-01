# ADR 0032 — The NCNN provider ABI: our own C shim over ncnn's public C++ API

Area: catalog

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-11 |
| Issue | [#284](https://github.com/Hawkynt/Polypiler/issues/284) (`ADP-NCNN-ABI-ADR`), for [#289](https://github.com/Hawkynt/Polypiler/issues/289) and the rest of [#283](https://github.com/Hawkynt/Polypiler/issues/283) |
| Requirements | [PRD §12](../prd/04-roadmap-and-delivery.md#s12) "a stable C ABI shim rather than binding undocumented C++ implementation details"; [PRD §15](../prd/04-roadmap-and-delivery.md#s15) "NCNN provider ABI strategy" |
| Evidence | [`evidence/0032`](evidence/0032): the three prototypes, their driver, [`run.sh`](evidence/0032/run.sh) and [`outputs.txt`](evidence/0032/outputs.txt) |

## Question

Through which native surface, linkage and provider build does the Rust adapter reach NCNN motion
interpolation, and which hosts does CI cover? PRD §12 already fixes a stable C ABI shim; open were what
the shim wraps, how it is linked, where the provider comes from and which hosts are covered.

## Decision

1. **Option 2: the shim is our own C++ over ncnn's public C++ API** (`ncnn::Net`, `ncnn::Extractor`,
   `ncnn::Mat`, `ncnn::Layer`), exporting the C header #289 specifies. It restates the interpolation
   pipeline (frames in 0..1 for RIFE, −0.5..0.5 for IFRNet, zero padding to a multiple of 128 or 32, the
   time as a plane, rounding back to bytes) and the warp layer, and compiles **no MediaDroid file**.
   MediaDroid's `networks.cpp`, `pair_networks.cpp`, `warp_layer.cpp` and `warp.comp` become the reference
   the restatement is held to, and option 1 built from them is the oracle (decision 5).
2. **Linkage: ncnn static inside the shim, the shim dynamic to the crate.** The shim is one shared library
   (`libpolypiler_ncnn.so`, `polypiler_ncnn.dll`) that links ncnn's static release library; the generated
   `polypiler-ncnn-sys` crate links the shim dynamically (`dylib`) and never links ncnn itself. ncnn's C++
   types never cross the boundary.
3. **Provider: Tencent ncnn 20261020, prebuilt releases**, the version and digests MediaDroid pins in
   `native/build.gradle.kts` at `7f8b6b995cbe54a6afb290a900748393bf01e272`: `ncnn-20261020-ubuntu-2204.zip`
   (SHA-256 `0e364326f6b6e225f1d1886e2127898c9d3383811a894e2680d156f589fe2641`, checked again here) and
   `ncnn-20261020-windows-vs2022.zip` (`ef9fe4463e5db0f41484ad25e91686e709b91e400858639aed631c280dfa91d4`).
   A source build (`full-source`, `699d9acc…b988`) only where no release exists (Linux arm64).
4. **Hosts:** linux x86-64 on the CPU is the floor every CI run covers. Vulkan on Linux through Mesa's
   software rasterizer lavapipe is a stated addition (decision 6). Windows x64 (the vs2022 release) and
   Linux arm64 (source build) are stated additions for later issues; neither was run for this record.
5. **Verification of the restatement:** the shim's output is compared byte for byte with option 1 (the
   same shim header built from MediaDroid's files at the pin) on the CPU. On the prototypes' network the
   two agree exactly (table below); #289 and #286 keep that comparison as a test.
6. **Vulkan:** ncnn accepts a device of type `VK_PHYSICAL_DEVICE_TYPE_CPU` (`gpu.cpp` of 20261020 gives it
   type 3 and does not skip it), and lavapipe ran the prototype network here. CI may therefore claim a
   Vulkan path on Linux through lavapipe, never a GPU: the shim's `plnn_device_available(PLNN_DEVICE_VULKAN)`
   reports what ncnn sees, and a report names the device (`llvmpipe`). The Vulkan path computes in half
   floats (MediaDroid's `configure`), so its output is compared with the CPU's by tolerance, not by bytes.
   The warp shader for that path is restated beside the CPU warp, from rife-ncnn-vulkan's (MIT).

## Options and evidence

Each prototype built the same C surface ([`ply_ncnn.h`](evidence/0032/ply_ncnn.h): open, between,
close, device probe) or, for option 3, the same steps in Rust, and interpolated the same frame pair at
`t = 0.5` on linux x86-64, CPU, four threads, full floats.

The network is **synthetic**: [`make_inputs.py`](evidence/0032/make_inputs.py) writes a graph shaped like
RIFE 4.x as rife-ncnn-vulkan runs it — inputs `in0`, `in1`, `in2` (the time plane), output `out0`, two
`rife.Warp` custom layers fed by a predicted flow, a sigmoid blend — with weights from a fixed linear
congruential sequence, and a synthetic 200×120 frame pair (not a multiple of 128, so the padding and the
cut run). The RIFE and IFRNet weights and MediaDroid's sample frames were **not** used: their clearance
is pending ([ADR 0033](0033-ncnn-licence-clearance.md)), and the audit of #287 lets a restricted asset be
touched only once it is granted. The comparison therefore proves that the three surfaces run the same
pipeline and the same custom layer identically, not RIFE's picture quality; #286 repeats it on the real
weights once they are cleared.

| | 1 — shim over MediaDroid's C++ | 2 — shim over ncnn's C++ API | 3 — ncnn's `c_api.h` from Rust |
| --- | --- | --- | --- |
| Output SHA-256 (CPU) | `8f8dc97b…65bc75` | `8f8dc97b…65bc75` | `8f8dc97b…65bc75` |
| Bytes differing from option 1 | — | 0 of 72 000 | 0 of 72 000 |
| Build (development host, load ≈ 50 on 16 cores) | 54.3 s (shim) | 8.2 s (shim) | 4.6 s (crate) |
| Binary | 24 289 024 B shim + 470 120 B driver | 24 204 216 B shim + driver | 24 741 192 B executable, ncnn inside |
| MediaDroid files compiled | 5 sources and 4 headers: `networks.cpp/.h`, `pair_networks.cpp`, `warp_layer.cpp/.h`, `shaders.cpp/.h`, `dain_layers.cpp/.h`; `warp.comp` for Vulkan | 0 | 0 |
| Surface bound | MediaDroid's `mediadroyd::openRife`/`Interpolator`, no stability promise | ncnn's public API, stable across its releases | ncnn's C API |
| Custom layer `rife.Warp` | MediaDroid's, CPU and Vulkan | ours, CPU (Vulkan shader to restate) | through `ncnn_net_register_custom_layer_by_type`: works, but **CPU only** — the C API has no `VkMat` or command buffer, so on Vulkan every warp would leave the device and come back |
| Vulkan through lavapipe | ran: 1 997 of 72 000 bytes differ from the CPU by 1 (half-float storage) | not built (shader not restated in the prototype) | not possible for the custom layer |

Option 1 pulls `dain_layers.cpp` into every build because `networks.cpp` registers DAIN's layers, and
`networks.h` declares XVFI (blocked by the audit; only its declaration is compiled). Its surface changes
whenever MediaDroid's does, with nothing to say it did — the binding PRD §12 rules out. Option 3 moves the
pipeline into Rust and keeps no shim, but loses the Vulkan warp. Option 2 keeps the C boundary PRD §12 asks
for, binds only a documented, stable API, compiles nothing of MediaDroid's and was byte-identical to option 1.

### Audit records each option touches (#287, `spec/adapters/ncnn/licence-audit.yaml`)

| Option | Records compiled (decision) | Records read only |
| --- | --- | --- |
| 1 | `native/src/networks.cpp`, `networks.h`, `pair_networks.cpp`, `warp_layer.cpp`, `warp_layer.h`, `shaders.cpp`, `shaders.h`, `stage/src/main/glsl/ncnn/warp.comp` (all `usable`); `native/src/dain_layers.cpp`, `dain_layers.h` (`usable`, but `usedBy: []` — the audit would need `ADP-NCNN-SHIM` added) | `native/build.gradle.kts` (`reference-only`), `native/jni/interpolator.cpp` (`reference-only`) |
| 2 | none | `networks.cpp`, `pair_networks.cpp`, `warp_layer.cpp`, `warp.comp` as the reference the restatement follows; `native/build.gradle.kts` for the provider's URLs and digests |
| 3 | none | as option 2 |

Every option also uses the external entry `ncnn` (`usable`, BSD-3-Clause) and, to produce a real frame,
the model records `rife-4.25-lite/flownet.*` and `ifrnet-s/ifrnet.*` (kind `model`), which wait for the
clearance of ADR 0033 whatever the option.

### Licence obligations of the linkage

The shim is Polypiler's own code (LGPL-3.0-or-later) unless the owner releases it under the terms of
[`LICENSE-OUTPUT.md`](../../LICENSE-OUTPUT.md), as the backends' helpers are — a decision ADR 0033 leaves
to the owner. Linked **dynamically**, an LGPL shim lets a generated crate keep its own licence: the crate
carries the LGPL notice and the shim's source offer, and the user can replace the library (LGPL-3.0
§4(d)(1)). Linked **statically** into a crate, the crate would have to ship its object files for relinking
(§4(d)(0)) — the reason decision 2 keeps the shim a shared library. ncnn inside the shim is BSD-3-Clause:
a binary distribution reproduces its copyright notice, conditions and disclaimer; its source build also
carries the zlib- and BSD-2-Clause-licensed components its `LICENSE.txt` lists.

## Toolchain keys proposed for `tooling/toolchains.lock`

Added by #289, the issue that first needs them (the lock's rule: "added by the issue that first needs it").

| Key | Version | Source | Probe |
| --- | --- | --- | --- |
| `ncnn` | `20261020` | `https://github.com/Tencent/ncnn/releases/download/20261020/ncnn-20261020-<archive>.zip`, digests of decision 3; tag `20261020` is commit `7e36d25cb153092ba87a60530455c7376fedf452` | `lib/pkgconfig/ncnn.pc`, line `Version: 1.0.20261020` |
| `cmake` | the runner's | the build of the shim (#289 already names it) | `cmake --version` |
| `vulkan-lavapipe` | Mesa `26.3.1` on the development host; the CI runner's `mesa-vulkan-drivers` | Mesa's lavapipe ICD; ncnn brings its own glslang and Vulkan loader shim (`NCNN_SIMPLEVK`), so no `vulkan-sdk` is needed | `vulkaninfo --summary`, `driverName = llvmpipe` |

No `vulkan-sdk` key: nothing of the SDK is used.

## Consequences

- #289 is edited to option 2: `ShimSourceWriter` writes the shim's own sources (pipeline and warp, CPU and
  Vulkan) instead of compiling the corpus files; the MediaDroid files move from its fixtures to its
  reference, and option 1, built in a test from the pinned files, becomes its byte-for-byte oracle on the CPU.
- The diagnostic `PLY0951` names linux/x86-64 as the supported floor; Vulkan on lavapipe is reported as
  the device it is.
- Prototypes not built here: Windows x64 and Linux arm64 (no runner of either on this host), the Vulkan warp
  of option 2 (a restatement of `warp.comp`, left to #289).
