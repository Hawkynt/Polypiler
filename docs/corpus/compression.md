# C# corpus: Hawkynt/CompressionWorkbench

Classes of `Hawkynt/CompressionWorkbench` at `21e609396e8fceb80e49185cc34cab7bce7f6483`, translated from C# and held
against the unmodified original compiled and run by `dotnet` on the same inputs (#2886): published values, which
the original has to reproduce first, and generated ones. Written by
`polypiler-tooling corpus csharp --repository Hawkynt/CompressionWorkbench --targets csharp,rust,python,perl,go,cpp,jvm --report <file>` from
`tooling/corpus/csharp.yaml`.

## Summary

| Target | Entries | Translated | Built and run | Every case passes |
| --- | ---: | ---: | ---: | ---: |
| csharp | 43 | 43 | 43 | 43 |
| rust | 43 | 35 | 35 | 35 |
| python | 43 | 43 | 43 | 42 |
| perl | 43 | 41 | 41 | 38 |
| go | 43 | 43 | 43 | 43 |
| cpp | 43 | 41 | 41 | 41 |
| jvm | 43 | 43 | 43 | 43 |

## Entries

| Entry | Class | Methods | Published / all cases | csharp | rust | python | perl | go | cpp | jvm |
| --- | --- | --- | ---: | --- | --- | --- | --- | --- | --- | --- |
| `checksum.adler` | `Adler` | `Compute16`, `Compute32`, `Compute64` | 5 / 113 | 113 / 113 pass | 113 / 113 pass | 113 / 113 pass | 113 / 113 pass | 113 / 113 pass | 113 / 113 pass | 113 / 113 pass |
| `checksum.fletcher` | `Fletcher` | `Compute8`, `Compute16`, `Compute32`, `Compute64` | 6 / 150 | 150 / 150 pass | 150 / 150 pass | 150 / 150 pass | 150 / 150 pass | 150 / 150 pass | 150 / 150 pass | 150 / 150 pass |
| `checksum.bsd` | `BsdChecksum` | `Compute` | 1 / 37 | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass |
| `checksum.sysv` | `SysVChecksum` | `Compute` | 1 / 37 | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass |
| `checksum.sum` | `SumChecksum` | `Compute8`, `Compute16`, `Compute32` | 1 / 109 | 109 / 109 pass | 109 / 109 pass | 109 / 109 pass | 109 / 109 pass | 109 / 109 pass | 109 / 109 pass | 109 / 109 pass |
| `checksum.lrc` | `Lrc` | `Compute` | 0 / 36 | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass |
| `checksum.xor` | `XorChecksum` | `Compute` | 0 / 36 | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass |
| `checksum.parity` | `Parity` | `BitParity`, `EvenParityBit`, `OddParityBit`, `BlockParity` | 1 / 805 | 805 / 805 pass | 805 / 805 pass | 805 / 805 pass | 805 / 805 pass | 805 / 805 pass | 805 / 805 pass | 805 / 805 pass |
| `checksum.internet` | `InternetChecksum` | `Compute` | 1 / 37 | 37 / 37 pass | refused: PLY1550: 'an array that is both owned and borrowed' cannot be expressed in Rust profile 'rust2024' (in the function 'Compute') | 37 / 37 pass | 3 / 37 pass; Compute(0001f203f4f5f6f7): expected 8717, got 53163 | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass |
| `checksum.nmea0183` | `Nmea0183` | `Compute` | 0 / 36 | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass |
| `checksum.crc32-register` | `RarCrc32Raw` | `Update` | 1 / 65 | 65 / 65 pass | refused: PLY1550: 'a global array used as a whole' cannot be expressed in Rust profile 'rust2024' (in the function 'Update') | 65 / 65 pass | 65 / 65 pass | 65 / 65 pass | 65 / 65 pass | 65 / 65 pass |
| `checksum.crc64-xz` | `RarCrc64` | `Update`, `Xz` | 1 / 101 | 101 / 101 pass | refused: PLY1550: 'a global array used as a whole' cannot be expressed in Rust profile 'rust2024' (in the function 'Update') | 101 / 101 pass | 101 / 101 pass | 101 / 101 pass | 101 / 101 pass | 101 / 101 pass |
| `checksum.crc32c` | `HammerCrc` | `Crc32`, `IscsiCrc32`, `DataCrc` | 2 / 138 | 138 / 138 pass | 138 / 138 pass | 138 / 138 pass | 138 / 138 pass | 138 / 138 pass | 138 / 138 pass | 138 / 138 pass |
| `codec.lzf-compress` | `LzfCompressor` | `Compress` | 3 / 39 | 39 / 39 pass | 39 / 39 pass | 39 / 39 pass | 39 / 39 pass | 39 / 39 pass | 39 / 39 pass | 39 / 39 pass |
| `codec.lzfx-decompress` | `LzfxDecompressor` | `Decompress` | 0 / 165 | 165 / 165 pass | 165 / 165 pass | 165 / 165 pass | 165 / 165 pass | 165 / 165 pass | 165 / 165 pass | 165 / 165 pass |
| `audio.alaw` | `ALawCodec` | `DecodeSample`, `EncodeSample` | 0 / 320 | 320 / 320 pass | 320 / 320 pass | 320 / 320 pass | 320 / 320 pass | 320 / 320 pass | 320 / 320 pass | 320 / 320 pass |
| `audio.mulaw` | `MuLawCodec` | `DecodeSample`, `EncodeSample` | 0 / 320 | 320 / 320 pass | 320 / 320 pass | 320 / 320 pass | 320 / 320 pass | 320 / 320 pass | 320 / 320 pass | 320 / 320 pass |
| `checksum.fnv` | `Fnv` | `Compute1_32`, `Compute1A_32`, `Compute1_64`, `Compute1A_64` | 5 / 261 | 261 / 261 pass | 261 / 261 pass | 261 / 261 pass | 261 / 261 pass | 261 / 261 pass | 261 / 261 pass | 261 / 261 pass |
| `checksum.dms` | `DmsCrc` | `Compute`, `Sum` | 1 / 73 | 73 / 73 pass | 73 / 73 pass | 73 / 73 pass | 73 / 73 pass | 73 / 73 pass | 73 / 73 pass | 73 / 73 pass |
| `checksum.paragon-adler32` | `ParagonAdler32` | `Compute` | 1 / 37 | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass |
| `checksum.tta-crc32` | `TtaCrc` | `Compute` | 1 / 37 | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass | 37 / 37 pass |
| `checksum.firmware-crc32` | `FirmwareCrc32` | `Update`, `Compute` | 2 / 102 | 102 / 102 pass | 102 / 102 pass | 102 / 102 pass | 102 / 102 pass | 102 / 102 pass | 102 / 102 pass | 102 / 102 pass |
| `codec.lzf-decompress` | `LzfDecompressor` | `Decompress` | 3 / 168 | 168 / 168 pass | 168 / 168 pass | 168 / 168 pass | 168 / 168 pass | 168 / 168 pass | 168 / 168 pass | 168 / 168 pass |
| `codec.lzrw1-decompress` | `Lzrw1Decompressor` | `Decompress` | 4 / 90 | 90 / 90 pass | 90 / 90 pass | 90 / 90 pass | 90 / 90 pass | 90 / 90 pass | 90 / 90 pass | 90 / 90 pass |
| `codec.lzma-dictionary-size` | `LzmaDictionarySize` | `Normalize` | 3 / 67 | 67 / 67 pass | 67 / 67 pass | 67 / 67 pass | 67 / 67 pass | 67 / 67 pass | 67 / 67 pass | 67 / 67 pass |
| `codec.zstd-codes` | `ZstdConstants` | `GetLitLengthCode`, `GetMatchLengthCode`, `GetOffsetCode` | 2 / 194 | 194 / 194 pass | 194 / 194 pass | 194 / 194 pass | 194 / 194 pass | 194 / 194 pass | 194 / 194 pass | 194 / 194 pass |
| `entropy.logistic` | `Logistic` | `Squash`, `Stretch` | 0 / 128 | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass |
| `audio.apu-length-table` | `ApuLengthTable` | `Lookup` | 2 / 66 | 66 / 66 pass | 66 / 66 pass | 66 / 66 pass | 66 / 66 pass | 66 / 66 pass | 66 / 66 pass | 66 / 66 pass |
| `filesystem.littlefs-format` | `LittleFsFormat` | `MakeTag`, `TagType`, `TagId`, `TagLength`, `Crc` | 1 / 321 | 321 / 321 pass | 321 / 321 pass | 321 / 321 pass | 321 / 321 pass | 321 / 321 pass | 321 / 321 pass | 321 / 321 pass |
| `filesystem.openvms-layout` | `OpenVmsLayout` | `LbnToByteOffset`, `FileHeaderByteOffset` | 0 / 128 | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass | 128 / 128 pass |
| `filesystem.unixv7-layout` | `UnixV7Layout` | `PdpInt32`, `Address3`, `InodeOffset` | 0 / 136 | 136 / 136 pass | refused: PLY1550: 'an array that is both owned and borrowed' cannot be expressed in Rust profile 'rust2024' (in the function 'PdpInt32') | 136 / 136 pass | 103 / 136 pass; PdpInt32(58e4): expected ! ArgumentOutOfRangeException: Specified argument was out of the range of valid values. (Parameter 'length'), got -78066880 | 136 / 136 pass | 136 / 136 pass | 136 / 136 pass |
| `codec.lzav` | `LzavCodec` | `Compress`, `Decompress` | 8 / 210 | 210 / 210 pass | refused: PLY1550: 'reference to storage' cannot be expressed in Rust profile 'rust2024' (in function Compress) | 210 / 210 pass | refused: PLY1751: operation 'reference to storage' cannot be emitted as Perl | 210 / 210 pass | refused: PLY1450: construct 'reference to storage' cannot be emitted as C++ | 210 / 210 pass |
| `codec.lzo1x-compress` | `Lzo1xEncoder` | `Compress` | 0 / 36 | 36 / 36 pass | 36 / 36 pass | 15 / 36 pass; Compress(ffa575bda08a8fea057ae39d80ff845c… 31 bytes): expected 000dffa575bda08a8fea057ae39d80ff… 36 bytes, got ? UnboundLocalError: cannot access local variable 'remainder' where it is not associated with a value | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass |
| `codec.lzo1x-decompress` | `Lzo1xDecompressor` | `Decompress`, `DecompressUpTo` | 2 / 334 | 334 / 334 pass | refused: PLY1550: 'reference to storage' cannot be expressed in Rust profile 'rust2024' (in function Decompress) | 334 / 334 pass | refused: PLY1751: operation 'reference to storage' cannot be emitted as Perl | 334 / 334 pass | refused: PLY1450: construct 'reference to storage' cannot be emitted as C++ | 334 / 334 pass |
| `codec.lzrw1-compress` | `Lzrw1Compressor` | `Compress` | 2 / 38 | 38 / 38 pass | 38 / 38 pass | 38 / 38 pass | 38 / 38 pass | 38 / 38 pass | 38 / 38 pass | 38 / 38 pass |
| `codec.lzfx-compress` | `LzfxCompressor` | `Compress` | 0 / 36 | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass |
| `codec.lznt1` | `Lznt1` | `Compress`, `Decompress` | 2 / 203 | 203 / 203 pass | refused: PLY1550: 'an array that is both owned and borrowed' cannot be expressed in Rust profile 'rust2024' (in the function 'Decompress') | 203 / 203 pass | 82 / 203 pass; Compress(b9): expected 0030b9, got 003002b9 | 203 / 203 pass | 203 / 203 pass | 203 / 203 pass |
| `codec.cbm-gcr` | `CbmGcr` | `Encode`, `Decode` | 6 / 78 | 78 / 78 pass | 78 / 78 pass | 78 / 78 pass | 78 / 78 pass | 78 / 78 pass | 78 / 78 pass | 78 / 78 pass |
| `transform.delta` | `DeltaFilter` | `Encode`, `Decode` | 4 / 132 | 132 / 132 pass | 132 / 132 pass | 132 / 132 pass | 132 / 132 pass | 132 / 132 pass | 132 / 132 pass | 132 / 132 pass |
| `transform.move-to-front` | `MoveToFrontTransform` | `Encode`, `Decode` | 2 / 74 | 74 / 74 pass | 74 / 74 pass | 74 / 74 pass | 74 / 74 pass | 74 / 74 pass | 74 / 74 pass | 74 / 74 pass |
| `transform.zle` | `ZleEncoding` | `Encode` | 3 / 39 | 39 / 39 pass | refused: PLY1550: 'a view of Intrinsic' cannot be expressed in Rust profile 'rust2024' (in the function 'Decode') | 39 / 39 pass | 39 / 39 pass | 39 / 39 pass | 39 / 39 pass | 39 / 39 pass |
| `transform.mcm-x86` | `McmX86Filter` | `Encode`, `Decode` | 0 / 201 | 201 / 201 pass | 201 / 201 pass | 201 / 201 pass | 201 / 201 pass | 201 / 201 pass | 201 / 201 pass | 201 / 201 pass |
| `audio.dfpwm` | `DfpwmCodec` | `Decompress`, `Compress` | 0 / 72 | 72 / 72 pass | 72 / 72 pass | 72 / 72 pass | 72 / 72 pass | 72 / 72 pass | 72 / 72 pass | 72 / 72 pass |
