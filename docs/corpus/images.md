# C# corpus: Hawkynt/PNGCrushCS

Classes of `Hawkynt/PNGCrushCS` at `9d8117695e12457bf0c1158d1fc6ebccc53acc45`, translated from C# and held
against the unmodified original compiled and run by `dotnet` on the same inputs (#2886): published values, which
the original has to reproduce first, and generated ones. Written by
`polypiler-tooling corpus csharp --repository Hawkynt/PNGCrushCS --targets csharp,rust,python,perl,go,cpp,jvm --report <file>` from
`tooling/corpus/csharp.yaml`.

## Summary

| Target | Entries | Translated | Built and run | Every case passes |
| --- | ---: | ---: | ---: | ---: |
| csharp | 25 | 25 | 25 | 25 |
| rust | 25 | 18 | 18 | 18 |
| python | 25 | 24 | 24 | 24 |
| perl | 25 | 22 | 22 | 20 |
| go | 25 | 25 | 25 | 25 |
| cpp | 25 | 25 | 25 | 25 |
| jvm | 25 | 25 | 25 | 25 |

## Entries

| Entry | Class | Methods | Published / all cases | csharp | rust | python | perl | go | cpp | jvm |
| --- | --- | --- | ---: | --- | --- | --- | --- | --- | --- | --- |
| `image.ccitt-fill-order` | `CcittFillOrder` | `Reverse` | 0 / 36 | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass |
| `image.frame-blend` | `FrameBlend` | `Average` | 0 / 36 | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass |
| `image.samcoupe-palette` | `SamCoupePalette` | `ToRgb`, `FromRgb`, `ToRgbTriplets` | 0 / 548 | 548 / 548 pass | 548 / 548 pass | 548 / 548 pass | 548 / 548 pass | 548 / 548 pass | 548 / 548 pass | 548 / 548 pass |
| `image.channel-scaling` | `ChannelScaling` | `Expand2`, `Expand3`, `Expand4`, `Expand5`, `Expand6`, `Reduce16` | 0 / 384 | 384 / 384 pass | 384 / 384 pass | 384 / 384 pass | 384 / 384 pass | 384 / 384 pass | 384 / 384 pass | 384 / 384 pass |
| `image.gray-ramp` | `IndexedPalette` | `GrayRamp` | 5 / 69 | 69 / 69 pass | 69 / 69 pass | 69 / 69 pass | 69 / 69 pass | 69 / 69 pass | 69 / 69 pass | 69 / 69 pass |
| `image.superhires-layout` | `SuperHiresLayout` | `SpriteOffset`, `ColumnSpriteOffset` | 0 / 128 | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass |
| `image.wsq-marker` | `WsqMarker` | `ReadUInt16BE` | 3 / 67 | 67 / 67 pass | 67 / 67 pass | 67 / 67 pass | 63 / 67 pass; ReadUInt16BE(ffa0, 0): expected 65440, got 24136736257671168 | 67 / 67 pass | 67 / 67 pass | 67 / 67 pass |
| `video.hap-snappy-encode` | `HapSnappyEncoder` | `Compress` | 1 / 37 | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 6 / 37 pass; Compress(05e89340): expected 040c05e89340, got ! IndexOutOfRange: offset 0  | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass |
| `image.packbits` | `PackBits` | `Pack`, `Unpack` | 2 / 203 | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass |
| `image.lz4-block` | `Lz4Block` | `PackLiteralOnly`, `Unpack` | 3 / 204 | 204 / 204 pass | refused: PLY1550: 'reference to storage' cannot be expressed in Rust profile 'rust2024' (in function DecodeInto) | 204 / 204 pass | refused: PLY1751: operation 'reference to storage' cannot be emitted as Perl | 204 / 204 pass | 204 / 204 pass | 204 / 204 pass |
| `image.pcx-rle` | `PcxRleCompressor` | `Compress`, `Decompress` | 3 / 205 | 205 / 205 pass | 205 / 205 pass | 205 / 205 pass | 205 / 205 pass | 205 / 205 pass | 205 / 205 pass | 205 / 205 pass |
| `image.tiff-packbits` | `PackBitsCompressor` | `Compress`, `Decompress` | 2 / 203 | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass |
| `image.ilbm-byterun1` | `ByteRun1Compressor` | `Encode`, `Decode` | 2 / 203 | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass |
| `image.rla-rle` | `RlaRleCompressor` | `Compress`, `Decompress` | 2 / 203 | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass |
| `image.dr-halo-rle` | `DrHaloRleCompressor` | `CompressScanline`, `DecompressScanline` | 3 / 205 | 205 / 205 pass | 205 / 205 pass | 205 / 205 pass | 205 / 205 pass | 205 / 205 pass | 205 / 205 pass | 205 / 205 pass |
| `image.wbmp-integer` | `WbmpMultiByteInt` | `Encode` | 6 / 70 | 70 / 70 pass | refused: PLY1550: 'reference to storage' cannot be expressed in Rust profile 'rust2024' (in function Decode) | refused: PLY1851: 'ref or out parameter of an exported function' cannot be expressed in Python profile 'py3.14' | refused: PLY1751: operation 'reference to storage' cannot be emitted as Perl | 70 / 70 pass | 70 / 70 pass | 70 / 70 pass |
| `image.adam7` | `Adam7` | `XStart`, `YStart`, `XStep`, `YStep` | 8 / 264 | 264 / 264 pass | 264 / 264 pass | 264 / 264 pass | 264 / 264 pass | 264 / 264 pass | 264 / 264 pass | 264 / 264 pass |
| `image.zx-spectrum` | `ZxSpectrumGraphics` | `LineOffset`, `Attribute` | 5 / 133 | 133 / 133 pass | refused: PLY1550: 'a view of Intrinsic' cannot be expressed in Rust profile 'rust2024' (in the function 'ChooseCell') | 133 / 133 pass | 133 / 133 pass | 133 / 133 pass | 133 / 133 pass | 133 / 133 pass |
| `video.vqa-format80` | `VqaFormat80` | `CompressLiterals`, `DecompressRelative` | 3 / 127 | 127 / 127 pass | 127 / 127 pass | 127 / 127 pass | 127 / 127 pass | 127 / 127 pass | 127 / 127 pass | 127 / 127 pass |
| `video.hap-snappy-decode` | `HapSnappyDecoder` | `Decompress` | 2 / 89 | 89 / 89 pass | refused: PLY1550: 'reference to storage' cannot be expressed in Rust profile 'rust2024' (in function Decompress) | 89 / 89 pass | refused: PLY1751: operation 'reference to storage' cannot be emitted as Perl | 89 / 89 pass | 89 / 89 pass | 89 / 89 pass |
| `image.fun-painter-rle` | `FunPainterRle` | `ChooseEscape`, `Pack`, `Unpack` | 3 / 442 | 442 / 442 pass | refused: PLY1550: 'a view of Intrinsic' cannot be expressed in Rust profile 'rust2024' (in the function 'ChooseEscape') | 442 / 442 pass | 442 / 442 pass | 442 / 442 pass | 442 / 442 pass | 442 / 442 pass |
| `image.public-painter-rle` | `PublicPainterCompressor` | `ChooseEscape`, `Compress`, `Decompress` | 2 / 441 | 441 / 441 pass | refused: PLY1550: 'a view of Intrinsic' cannot be expressed in Rust profile 'rust2024' (in the function 'ChooseEscape') | 441 / 441 pass | 441 / 441 pass | 441 / 441 pass | 441 / 441 pass | 441 / 441 pass |
| `image.tga-rle` | `TgaRleCompressor` | `Compress`, `Decompress` | 2 / 570 | 570 / 570 pass | 570 / 570 pass | 570 / 570 pass | 570 / 570 pass | 570 / 570 pass | 570 / 570 pass | 570 / 570 pass |
| `image.icns-rle` | adapter `IcnsPlanes` with `IcnsRleCompressor` | `Compress`, `Decompress` | 2 / 218 | 218 / 218 pass | refused: PLY1550: 'an array of u8[]' cannot be expressed in Rust profile 'rust2024' (in the function 'IcnsRleCompressor_Decompress') | 218 / 218 pass | 218 / 218 pass | 218 / 218 pass | 218 / 218 pass | 218 / 218 pass |
| `image.jxl-bits` | adapter `JxlBits` with `JxlBitWriter` | `Fields`, `Numbers` | 1 / 209 | 209 / 209 pass | 209 / 209 pass | 209 / 209 pass | 209 / 209 pass | 209 / 209 pass | 209 / 209 pass | 209 / 209 pass |
