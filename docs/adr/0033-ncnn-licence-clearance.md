# ADR 0033 — Licence clearance for the NCNN provider, the RIFE and IFRNet weights and the sample frames

Area: catalog

| | |
| --- | --- |
| Status | proposed — the evidence is recorded; the decision per item and use is the owner's and is pending |
| Index | [decision records](README.md) |
| Date | 2026-12-11 (evidence) |
| Issue | [#285](https://github.com/Hawkynt/Polypiler/issues/285) (`ADP-NCNN-CLEARANCE`), for [#286](https://github.com/Hawkynt/Polypiler/issues/286), [#796](https://github.com/Hawkynt/Polypiler/issues/796) and [#289](https://github.com/Hawkynt/Polypiler/issues/289) |
| Requirements | [PRD §2](../prd/01-product-and-targets.md#s2) "Require explicit legal approval before shipping restricted model code or weights"; [PRD §12](../prd/04-roadmap-and-delivery.md#s12) "Model license and commercial-use conditions are release blockers" |
| Audit | [`spec/adapters/ncnn/licence-audit.yaml`](../../spec/adapters/ncnn/licence-audit.yaml) (#287), `clearance: pending` |

## Question

Which of the audited native files, model weights, provider binaries and sample frames may this
repository fetch, link, run in CI, store as fixtures and place in generated packages — and under which
terms may the optional pure-Rust inference path be distributed?

The owner decision of 2026-11-13 on open-source code licences (`backlog/README.md`) covers code only.
Weights, restricted assets and research-only terms stay blocked until the owner decides them here. This
record gathers the facts from the primary sources and recommends; it does **not** grant. Until the
owner's written decision is recorded below, the audit's `clearance` stays `pending`, the licence policy
gets no override, and no restricted asset is touched — the prototypes of [ADR 0032](0032-ncnn-provider-abi.md)
ran on a synthetic network for exactly that reason.

## Evidence from the primary sources

All upstream files were read through the GitHub API on 2026-12-11 at the commits named; the MediaDroid
files at the corpus pin `7f8b6b995cbe54a6afb290a900748393bf01e272`. Git blob IDs compare files exactly.

### ncnn, the provider

- `Tencent/ncnn` tag `20261020` is commit `7e36d25cb153092ba87a60530455c7376fedf452`. Its `LICENSE.txt`,
  lines 3–4: "If you have downloaded a copy of the ncnn binary from Tencent, please note that the ncnn
  binary is licensed under the BSD 3-Clause License. If you have downloaded a copy of the ncnn source code
  … licensed under the BSD 3-Clause License, except for the third-party components listed below" — zlib
  (`neon_mathfun.h`, `sse_mathfun.h`, `avx_mathfun.h`), BSD-2-Clause (squeezenet 1.1, `caffe.proto`),
  BSD-3-Clause (`android.toolchain.cmake`).
- The release `ncnn-20261020-ubuntu-2204.zip` has the SHA-256 MediaDroid pins
  (`0e364326…0e2641`, checked on download for ADR 0032). MediaDroid's `app/THIRD-PARTY-NOTICE.ncnn.txt`
  reproduces the same text.
- Obligations: BSD-3-Clause — keep the copyright notice, conditions and disclaimer with source and binary
  redistribution; no endorsement. Nothing restricts fetching, linking or running.

### RIFE 4.25 lite (`app/src/main/assets/models/rife-4.25-lite/flownet.{param,bin}`)

| Link of the chain | Source, commit | What it states |
| --- | --- | --- |
| The trained model `flownet.pkl` | [`hzwer/Practical-RIFE`](https://github.com/hzwer/Practical-RIFE) `bbfd2ea90910789a860ea3e2b32a240cd577b75e`, `README.md` line 16; `LICENSE` | "The content of these links is under the same MIT license as this project." The 4.25.lite link (Google Drive, 2024-10-20) is one of those links (line 19). `LICENSE`: MIT, "Copyright (c) 2021 hzwer". **The weights are stated MIT explicitly.** |
| The ncnn conversion | [`TNTwise/rife-ncnn-vulkan`](https://github.com/TNTwise/rife-ncnn-vulkan) `13338e38debe2e400b3eeecf6792312d01a692f9`, `models/rife-v4.25-lite/`, added in commit `4d37e2c9d3a6b2df7de821f7464fec09e76588cd` (2024-10-20, "rife-v4.25"); `LICENSE` | Repository `LICENSE`: MIT, "Copyright (c) 2020 nihui". **No statement specific to the converted model files**: they are covered by the repository's MIT licence only by being in it. A format conversion adds no creative choice of its own, so it plausibly carries the MIT of the upstream weights — that is a judgement, not a statement. |
| MediaDroid's copy | `app/src/main/assets/models/rife-4.25-lite/`, notice `app/THIRD-PARTY-NOTICE.RIFE.txt` | Git blobs `f9f37b87dc9fbd5ffa9845b912cbd5ccaeea82b1` (`flownet.bin`, 11 276 252 B) and `de23a29edab52390e042decf0fe62e5afaf2e9f1` (`flownet.param`, 35 830 B) — **identical** to TNTwise's at the commit above. The notice carries Practical-RIFE's and rife-ncnn-vulkan's MIT texts. |
| Training data | Practical-RIFE `README.md` at the commit above | **Not stated** for 4.25 lite. The RIFE paper and [`hzwer/ECCV2022-RIFE`](https://github.com/hzwer/ECCV2022-RIFE) (`5d8adbdd40e12c2c8f91930eff838aebe561c086`, MIT) train and benchmark on Vimeo-90K. |

### IFRNet-S (`app/src/main/assets/models/ifrnet-s/ifrnet.{param,bin}`)

| Link of the chain | Source, commit | What it states |
| --- | --- | --- |
| The model | [`ltkong218/IFRNet`](https://github.com/ltkong218/IFRNet) `b117bcafcf074b2de756b882f8a6ca02c3169bfe`, `README.md` lines 33 and 40–47; `LICENSE` | Pre-trained checkpoints are a Dropbox link; **no licence statement for them** in the README. Repository `LICENSE`: MIT, "Copyright (c) 2022 Lingtong Kong". `IFRNet_S` is trained on the Vimeo-90K triplets (`train_vimeo90k.py --model_name 'IFRNet_S'`). |
| The ncnn conversion | [`nihui/ifrnet-ncnn-vulkan`](https://github.com/nihui/ifrnet-ncnn-vulkan) `3592a70355ec011fe7cefb3a9ba08b63d82a2b6d`, `models/IFRNet_S_Vimeo90K/`; `LICENSE` | Repository `LICENSE`: MIT, "Copyright (c) 2022 nihui"; README line 18: "This package includes all the binaries and models required". No model-specific statement. |
| MediaDroid's copy | `app/src/main/assets/models/ifrnet-s/`, notice `app/THIRD-PARTY-NOTICE.IFRNet.txt` | Git blobs `3031e4ff28b16897a39eb55a373ade46ce2695ab` (`ifrnet.bin`, 5 921 992 B) and `6cd85f187e99faf11656dae10c8fd5c41342bd14` (`ifrnet.param`, 13 490 B) — **identical** to nihui's. |

So the IFRNet weights are MIT only through the repository licences of the code that ships them; neither
author states a licence for the trained weights themselves.

### Vimeo-90K, the training data

- [`anchen1011/toflow`](https://github.com/anchen1011/toflow) `941eae530199e646118cc5ec36b4a8896ebeb24b`:
  `LICENSE` MIT, "Copyright (c) 2017 Baian Chen (Andrew)" — the code and download scripts. `README.md`
  lines 105–121: Vimeo-90K "is built upon 5,846 selected videos downloaded from vimeo.com"; the triplet
  set is 73 171 sequences from 15k clips.
- The dataset page `http://toflow.csail.mit.edu/` (fetched 2026-12-11) states **no licence or terms of
  use** for the dataset.
- Neither the dataset nor the model authors state a restriction on the use of weights trained on it. The
  frames are clips of third-party Vimeo uploads under their uploaders' terms; whether those reach a model
  trained on them is an open legal question this record cannot settle.

### The sample frames

- `core/player/src/test/resources/temporal-denoise/frame0.ppm` … `frame4.ppm` (64×48) are written by
  `make-input.py` beside them: "Fixed arithmetic only, the same files on every run" — soft shapes, a
  moving bar and a linear-congruential grain. Synthetic, written by the repository owner, in a repository
  licensed LGPL-3.0-or-later; no third-party content. (The `<a>-<b>.ppm` files beside them are FFmpeg
  atadenoise results, LGPL-2.1-or-later, and are not needed here.)
- An in-between derived from them by RIFE is an output of the model. MIT places no condition on outputs;
  whether the output of a model trained on Vimeo-90K carries any claim is the same open question as above.

### The pure-Rust path (#796, PRD §8 P5 "optional, separately licensed")

An emitted model crate embeds the converted weights, so it carries the weights' terms (MIT notices of
Practical-RIFE and the conversion, or of IFRNet) in addition to the licence of the generated code
([`LICENSE-OUTPUT.md`](../../LICENSE-OUTPUT.md): MIT for Polypiler's helpers, the source's licence
otherwise). The three options of #285: same licence as the generated output; a separate licence file per
emitted crate carrying the weights' terms; no distribution of emitted model crates at all.

### Linkage obligations on a generated crate

With [ADR 0032](0032-ncnn-provider-abi.md): the crate links the shim dynamically and ncnn sits inside
the shim. The crate carries the shim's LGPL-3.0-or-later notice and source offer (LGPL-3.0 §4(d)(1); a
user can replace the shared library) and ncnn's BSD-3-Clause notice wherever the shim's binary travels.
Were the shim released under `LICENSE-OUTPUT.md`'s MIT terms like the helpers, only notices would remain.
Which of the two the shim is under is the owner's choice.

## Items, uses and recommendation

Uses as #285 names them: `local-run` (a maintainer's machine), `ci-run` (fetched and run by CI, nothing
published), `fixture` (stored in this repository), `package` (inside a generated package).

| Item | Licence found | Gap | Recommendation | Owner's decision |
| --- | --- | --- | --- | --- |
| ncnn 20261020 prebuilt releases | BSD-3-Clause (binary) | none | grant `local-run`, `ci-run`; `package` with its notice (only if a package ever ships the shim, which #289 rules out) | **pending** |
| MediaDroid's `usable` code records | LGPL-3.0-or-later, MIT-origin parts with notices | none; ADR 0032 compiles none of them | nothing to grant for option 2; reference use only | **pending** |
| RIFE 4.25 lite weights | MIT, stated for the weights by Practical-RIFE; conversion under the converter's repository MIT | conversion has no weight-specific statement; training data unstated | grant `local-run` and `ci-run` (fetched by digest from the pin, never stored); refuse `fixture` and `package` until the owner accepts the conversion and training-data gaps — option 1 of #285 | **pending** |
| IFRNet-S weights | MIT only through the repositories' code licences | no weight-specific statement by either author; trained on Vimeo-90K | as RIFE, option 1 | **pending** |
| Sample frames `temporal-denoise/frame*.ppm` | LGPL-3.0-or-later, synthetic, owner-written | none | grant `fixture` (regenerated by `make-input.py` or copied with the repository's notice) | **pending** |
| A reference in-between derived from the frames | output of the model | inherits the weights' open training-data question | grant `fixture` only together with `ci-run` of the weights | **pending** |
| Pure-Rust model crates (#796) | weights' terms + generated code's | as the weights | a separate licence file per emitted crate carrying the weights' terms, and no distribution until the weights are granted `package` | **pending** |
| `xvfi.cpp`, XVFI weights | research and education only | — | stays `blocked` (the audit's decision; no grant possible) | — |

Recommended as a whole: **option 1 of #285** — CI may fetch and run the RIFE and IFRNet weights from the
pinned corpus by digest, nothing is packaged, packages reference user-provided weights; outcome A of
#286 becomes possible. Option 2 (redistribution) needs the owner to accept that the converted files are
covered by the upstream MIT statements and that Vimeo-90K places no condition on trained weights.

## What follows once the owner decides

- The owner's written decision per row goes into the last column, with the date; this record becomes
  `accepted` (or `rejected`).
- `spec/adapters/ncnn/licence-audit.yaml`: `clearance` becomes `granted` or `refused`, `adr:
  docs/adr/0033-ncnn-licence-clearance.md`, `date:` the decision's date. The schema forbids filling `adr`
  and `date` while the status is `pending`, so they stay `null` until then.
- If `package` is granted for any model file: reviewed overrides for `*.param` and `*.bin` in
  `tooling/licensing/policy.yaml`, each naming the reviewer — the entries below, which this record
  proposes and does **not** apply (the restricted-asset rule stays in force until the owner signs them).

### Proposed overrides, not applied

Only for the items the owner grants `package`; an item granted no more than `ci-run` gets none. A glob
with `/` matches the whole scanned path (`LicencePolicy.Matches`), hence the leading `**/`.

```yaml
  - glob: '**/app/src/main/assets/models/rife-4.25-lite/flownet.*'
    licence: MIT
    reason: RIFE 4.25 lite weights, stated MIT by Practical-RIFE (README line 16), converted unchanged by TNTwise/rife-ncnn-vulkan (MIT); ADR 0033
    reviewer: <the owner, on granting package>
  - glob: '**/app/src/main/assets/models/ifrnet-s/ifrnet.*'
    licence: MIT
    reason: IFRNet-S weights from nihui/ifrnet-ncnn-vulkan and ltkong218/IFRNet (both MIT, no weight-specific statement; trained on Vimeo-90K, which states no terms); ADR 0033
    reviewer: <the owner, on granting package>
```
- #286 moves to ready with outcome A (`ci-run` granted) or is completed as outcome B (the blocker
  recorded); #796 records the terms of the pure-Rust path.
