# C# corpus: Hawkynt/PNGCrushCS

Classes of `Hawkynt/PNGCrushCS` at `9d8117695e12457bf0c1158d1fc6ebccc53acc45`, translated from C# and held
against the unmodified original compiled and run by `dotnet` on the same inputs (#2886): published values, which
the original has to reproduce first, and generated ones. Written by
`polypiler-tooling corpus csharp --repository Hawkynt/PNGCrushCS --targets csharp,rust,python,perl,go,cpp,jvm --report <file>` from
`tooling/corpus/csharp.yaml`.

## Summary

| Target | Entries | Translated | Built and run | Every case passes |
| --- | ---: | ---: | ---: | ---: |
| csharp | 8 | 8 | 8 | 8 |
| rust | 8 | 8 | 7 | 7 |
| python | 8 | 8 | 8 | 8 |
| perl | 8 | 8 | 8 | 6 |
| go | 8 | 8 | 8 | 8 |
| cpp | 8 | 8 | 7 | 7 |
| jvm | 8 | 8 | 8 | 8 |

## Entries

| Entry | Class | Methods | Published / all cases | csharp | rust | python | perl | go | cpp | jvm |
| --- | --- | --- | ---: | --- | --- | --- | --- | --- | --- | --- |
| `image.ccitt-fill-order` | `CcittFillOrder` | `Reverse` | 0 / 36 | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass |
| `image.frame-blend` | `FrameBlend` | `Average` | 0 / 36 | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass |
| `image.samcoupe-palette` | `SamCoupePalette` | `ToRgb`, `FromRgb`, `ToRgbTriplets` | 0 / 548 | 548 / 548 pass | 548 / 548 pass | 548 / 548 pass | 548 / 548 pass | 548 / 548 pass | 548 / 548 pass | 548 / 548 pass |
| `image.channel-scaling` | `ChannelScaling` | `Expand2`, `Expand3`, `Expand4`, `Expand5`, `Expand6`, `Reduce16` | 0 / 384 | 384 / 384 pass | 384 / 384 pass | 384 / 384 pass | 384 / 384 pass | 384 / 384 pass | 384 / 384 pass | 384 / 384 pass |
| `image.gray-ramp` | `IndexedPalette` | `GrayRamp` | 5 / 69 | 69 / 69 pass | 69 / 69 pass | 69 / 69 pass | 69 / 69 pass | 69 / 69 pass | 69 / 69 pass | 69 / 69 pass |
| `image.superhires-layout` | `SuperHiresLayout` | `SpriteOffset`, `ColumnSpriteOffset` | 0 / 128 | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass |
| `image.wsq-marker` | `WsqMarker` | `ReadUInt16BE` | 3 / 67 | 67 / 67 pass | 67 / 67 pass | 67 / 67 pass | 63 / 67 pass; ReadUInt16BE(ffa0, 0): expected 65440, got 24160633913899008 | 67 / 67 pass | 67 / 67 pass | 67 / 67 pass |
| `video.hap-snappy-encode` | `HapSnappyEncoder` | `Compress` | 1 / 37 | 37 / 37 pass | does not build: E0308: mismatched types | 37 / 37 pass | 6 / 37 pass; Compress(05e89340): expected 040c05e89340, got ! IndexOutOfRange: offset 0  | 37 / 37 pass | does not build: 'hash' cannot be used as a function | 37 / 37 pass |
