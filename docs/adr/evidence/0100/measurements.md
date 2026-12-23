Fixtures: the 20 largest of 112 imported prototype fixtures by expression nodes, and the smallest (last row). Runtime 10.0.14, 16 logical processors, load average 47.80 at the end of the run, 10 runs per fixture and option, medians.

## Per fixture

| Fixture | Tree size | Functions converted | Blocks | Values | Option | Construction µs (median of 10) | Rewrite µs (median of 10) | Allocated KB construction | Allocated KB rewrite | Retained KB | Rewrites | Canonicalization µs (median of 10) | Canonicalized operations |
| --- | ---: | ---: | ---: | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| wide/OperatorsWide.cs | 1894 | 398/398 | 822 | 1685 | arena | 5998 | 1679 | 876.9 | 118.9 | 452.9 | 0 | 358 | 137 |
| wide/OperatorsWide.cs | 1894 | 398/398 | 822 | 1685 | records | 29559 | 4296 | 2517.7 | 107.8 | 1142.2 | 0 | 991 | 137 |
| collections/Collections.cs | 830 | 11/30 | 47 | 201 | arena | 849 | 140 | 91.9 | 22.7 | 24.1 | 0 | 40 | 20 |
| collections/Collections.cs | 830 | 11/30 | 47 | 201 | records | 3107 | 227 | 244.1 | 21.5 | 108.7 | 0 | 72 | 20 |
| spans/Spans.cs | 693 | 29/29 | 107 | 548 | arena | 1508 | 424 | 215.1 | 64.6 | 95.3 | 3 | 107 | 56 |
| spans/Spans.cs | 693 | 29/29 | 107 | 548 | records | 12382 | 1023 | 642.1 | 60.8 | 276.2 | 3 | 201 | 56 |
| sequences/Pipelines.cs | 674 | 8/37 | 21 | 43 | arena | 319 | 50 | 37.2 | 5.3 | 11.2 | 1 | 9 | 1 |
| sequences/Pipelines.cs | 674 | 8/37 | 21 | 43 | records | 630 | 113 | 80.0 | 6.1 | 37.2 | 1 | 13 | 1 |
| optional/Find.cs | 625 | 49/49 | 277 | 560 | arena | 3348 | 609 | 340.2 | 82.3 | 138.1 | 5 | 126 | 29 |
| optional/Find.cs | 625 | 49/49 | 277 | 560 | records | 11886 | 1006 | 914.9 | 105.8 | 396.6 | 5 | 201 | 29 |
| wide/StatementsWide.cs | 569 | 51/57 | 280 | 600 | arena | 5488 | 1132 | 358.8 | 113.3 | 134.7 | 3 | 104 | 77 |
| wide/StatementsWide.cs | 569 | 51/57 | 280 | 600 | records | 11852 | 2197 | 926.7 | 138.9 | 403.1 | 3 | 251 | 77 |
| recognize/RecognizeEndianLoad.cs | 527 | 16/16 | 32 | 431 | arena | 444 | 205 | 99.7 | 32.1 | 48.7 | 0 | 88 | 101 |
| recognize/RecognizeEndianLoad.cs | 527 | 16/16 | 32 | 431 | records | 2123 | 192 | 411.8 | 26.8 | 182.8 | 0 | 146 | 101 |
| Operators.cs | 471 | 120/120 | 256 | 428 | arena | 915 | 208 | 253.0 | 32.3 | 130.4 | 0 | 69 | 47 |
| Operators.cs | 471 | 120/120 | 256 | 428 | records | 5578 | 412 | 695.6 | 30.4 | 312.1 | 0 | 136 | 47 |
| recognize/SipHash24Spelled.cs | 465 | 1/1 | 17 | 335 | arena | 756 | 214 | 90.0 | 35.3 | 44.6 | 0 | 73 | 69 |
| recognize/SipHash24Spelled.cs | 465 | 1/1 | 17 | 335 | records | 4084 | 242 | 324.0 | 34.7 | 142.1 | 0 | 147 | 69 |
| wide/Conversions.cs | 450 | 220/220 | 440 | 450 | arena | 967 | 241 | 415.5 | 41.9 | 215.7 | 0 | 67 | 0 |
| wide/Conversions.cs | 450 | 220/220 | 440 | 450 | records | 5950 | 519 | 1014.7 | 36.7 | 450.8 | 0 | 116 | 0 |
| sequences/Iterators.cs | 414 | 18/44 | 38 | 130 | arena | 524 | 98 | 77.0 | 14.9 | 26.3 | 1 | 22 | 10 |
| sequences/Iterators.cs | 414 | 18/44 | 38 | 130 | records | 1075 | 194 | 183.6 | 14.8 | 64.0 | 1 | 35 | 10 |
| recognize/RecognizeBitReverse.cs | 378 | 9/9 | 30 | 319 | arena | 377 | 168 | 77.0 | 31.1 | 38.8 | 0 | 56 | 91 |
| recognize/RecognizeBitReverse.cs | 378 | 9/9 | 30 | 319 | records | 1709 | 230 | 313.0 | 27.6 | 140.7 | 0 | 130 | 91 |
| recognize/XxHash32Spelled.cs | 351 | 1/1 | 14 | 271 | arena | 431 | 142 | 70.6 | 23.3 | 33.0 | 0 | 59 | 79 |
| recognize/XxHash32Spelled.cs | 351 | 1/1 | 14 | 271 | records | 1647 | 191 | 264.8 | 21.7 | 118.4 | 0 | 134 | 79 |
| recognize/RecognizePopCountSwar.cs | 310 | 10/10 | 20 | 237 | arena | 278 | 118 | 51.3 | 22.4 | 28.0 | 0 | 47 | 76 |
| recognize/RecognizePopCountSwar.cs | 310 | 10/10 | 20 | 237 | records | 1137 | 151 | 223.9 | 17.9 | 110.0 | 0 | 105 | 76 |
| resources/Scopes.cs | 310 | 10/23 | 22 | 91 | arena | 548 | 67 | 60.4 | 8.5 | 17.5 | 0 | 16 | 4 |
| resources/Scopes.cs | 310 | 10/23 | 22 | 91 | records | 901 | 96 | 132.2 | 8.5 | 48.6 | 0 | 23 | 4 |
| pointers/Pointers.cs | 308 | 24/24 | 65 | 231 | arena | 957 | 197 | 128.6 | 24.3 | 47.9 | 1 | 37 | 16 |
| pointers/Pointers.cs | 308 | 24/24 | 65 | 231 | records | 1860 | 221 | 325.9 | 24.1 | 132.9 | 1 | 45 | 16 |
| recognize/RecognizeEndianStore.cs | 275 | 11/11 | 22 | 221 | arena | 396 | 100 | 57.9 | 16.2 | 27.0 | 0 | 37 | 27 |
| recognize/RecognizeEndianStore.cs | 275 | 11/11 | 22 | 221 | records | 1087 | 106 | 206.8 | 13.4 | 90.0 | 0 | 54 | 27 |
| wide/Library.cs | 264 | 83/83 | 170 | 257 | arena | 580 | 116 | 195.3 | 20.8 | 89.5 | 0 | 35 | 19 |
| wide/Library.cs | 264 | 83/83 | 170 | 257 | records | 1549 | 181 | 475.1 | 18.2 | 202.9 | 0 | 49 | 19 |
| functions/Closures.cs | 259 | 8/22 | 15 | 38 | arena | 243 | 30 | 21.7 | 3.2 | 9.1 | 0 | 10 | 7 |
| functions/Closures.cs | 259 | 8/22 | 15 | 38 | records | 562 | 36 | 56.4 | 2.5 | 23.3 | 0 | 17 | 7 |
| Arrays.cs | 236 | 21/21 | 53 | 179 | arena | 679 | 114 | 91.1 | 17.2 | 35.4 | 0 | 32 | 16 |
| Arrays.cs | 236 | 21/21 | 53 | 179 | records | 2988 | 236 | 240.6 | 17.4 | 100.4 | 0 | 55 | 16 |
| interop/Missing.cs | 0 | 0/0 | 0 | 0 | arena | 2 | 0 | 0.0 | 0.0 | 0.0 | 0 | 0 | 0 |
| interop/Missing.cs | 0 | 0/0 | 0 | 0 | records | 1 | 0 | 0.0 | 0.0 | 0.0 | 0 | 0 | 0 |

## Totals

| Option | Construction µs (sum of medians) | Rewrite µs (sum of medians) | Allocated KB construction | Allocated KB rewrite | Retained KB | Canonicalization µs (sum of medians) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| arena | 25606 | 6054 | 3609.2 | 730.6 | 1648.1 | 1389 |
| records | 101667 | 11870 | 10193.9 | 735.6 | 4482.8 | 2920 |

## Agreement with IrInterpreter

| Fixture | Functions run | Vectors | Agree before propagation | Agree after (arena) | Agree after (records) | Texts identical |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| wide/OperatorsWide.cs | 319 | 2552 | 2552 | 2552 | 2552 | yes |
| collections/Collections.cs | 0 | 0 | 0 | 0 | 0 | yes |
| spans/Spans.cs | 0 | 0 | 0 | 0 | 0 | yes |
| sequences/Pipelines.cs | 0 | 0 | 0 | 0 | 0 | yes |
| optional/Find.cs | 0 | 0 | 0 | 0 | 0 | yes |
| wide/StatementsWide.cs | 23 | 184 | 184 | 184 | 184 | yes |
| recognize/RecognizeEndianLoad.cs | 0 | 0 | 0 | 0 | 0 | yes |
| Operators.cs | 120 | 960 | 960 | 960 | 960 | yes |
| recognize/SipHash24Spelled.cs | 0 | 0 | 0 | 0 | 0 | yes |
| wide/Conversions.cs | 144 | 1152 | 1152 | 1152 | 1152 | yes |
| sequences/Iterators.cs | 0 | 0 | 0 | 0 | 0 | yes |
| recognize/RecognizeBitReverse.cs | 9 | 72 | 72 | 72 | 72 | yes |
| recognize/XxHash32Spelled.cs | 0 | 0 | 0 | 0 | 0 | yes |
| recognize/RecognizePopCountSwar.cs | 10 | 80 | 80 | 80 | 80 | yes |
| resources/Scopes.cs | 0 | 0 | 0 | 0 | 0 | yes |
| pointers/Pointers.cs | 0 | 0 | 0 | 0 | 0 | yes |
| recognize/RecognizeEndianStore.cs | 0 | 0 | 0 | 0 | 0 | yes |
| wide/Library.cs | 2 | 16 | 16 | 16 | 16 | yes |
| functions/Closures.cs | 1 | 8 | 8 | 8 | 8 | yes |
| Arrays.cs | 0 | 0 | 0 | 0 | 0 | yes |
| interop/Missing.cs | 0 | 0 | 0 | 0 | 0 | yes |

## Functions not converted (by reason)

- IrForEachCollection: 15
- IrForEachSequence: 18
- IrLambda: 40
- IrStep of a place: 6
- IrTry: 19
- IrUsing: 9

## Fixtures the C# frontend refuses

- dispatch/CtorVirtual.cs
- generics/Recursion.cs
- resources/AsyncScope.cs
- resources/StructScope.cs

## Lines of code

| File | Role | Non-blank lines |
| --- | --- | ---: |
| Arena.cs | option 1 | 126 |
| Records.cs | option 3 | 154 |
| Form.cs | shared interface | 40 |
| Lowering.cs | shared construction | 379 |
| Propagation.cs | shared rewrite | 114 |
