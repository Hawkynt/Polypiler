Fixtures: the 20 largest of 113 imported prototype fixtures by expression nodes and the smallest (last row) for time; those and the alias stand-ins for precision and forwarding. Runtime 10.0.14, 16 logical processors, load average 3.43 at the end of the run, 10 runs per fixture and option, medians. Walk limit 100 steps.

## Construction, queries and invalidation

| Fixture | Tree size | Functions | Memory instructions | Loads | Stores | Option | Shape | Access query µs | CFG µs | Build µs | Allocated KB | Clobber queries µs | Stores removed | µs per removal | Touched per removal | Build µs per function |
| --- | ---: | ---: | ---: | ---: | ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| wide/OperatorsWide.cs | 1894 | 398/398 | 0 | 0 | 0 | option 1 | 0 partitions, 0 nodes, 0 phis | 5198 | 361 | 540 | 538.1 | 98 | 0 | - | - | 1.4 |
| wide/OperatorsWide.cs | 1894 | 398/398 | 0 | 0 | 0 | option 3 | 0 partitions, 0 nodes, 0 phis; 0 versions, 0 params, 0 edge args, 0 consumers | 5198 | 354 | 580 | 706.0 | 98 | 0 | - | - | 1.5 |
| wide/OperatorsWide.cs | 1894 | 398/398 | 0 | 0 | 0 | option 2 (construction only) | 0 versions, 0 params, 0 edge args, 0 consumers | 5198 | 377 | 775 | 525.7 | - | 0 | - | - | 1.9 |
| collections/Collections.cs | 830 | 11/30 | 66 | 2 | 2 | option 1 | 13 partitions, 81 nodes, 4 phis | 1639 | 42 | 202 | 73.8 | 23 | 2 | 6.05 | 0.50 | 18.3 |
| collections/Collections.cs | 830 | 11/30 | 66 | 2 | 2 | option 3 | 3 partitions, 17 nodes, 0 phis; 10 versions, 4 params, 8 edge args, 60 consumers | 1639 | 51 | 228 | 60.5 | 25 | 2 | 6.30 | 0.50 | 20.7 |
| collections/Collections.cs | 830 | 11/30 | 66 | 2 | 2 | option 2 (construction only) | 13 versions, 4 params, 8 edge args, 77 consumers | 1639 | 41 | 180 | 53.1 | - | 2 | 3.55 | 1.00 | 16.3 |
| spans/Spans.cs | 693 | 29/29 | 178 | 86 | 7 | option 1 | 58 partitions, 286 nodes, 15 phis | 5542 | 82 | 419 | 240.8 | 187 | 7 | 4.53 | 3.43 | 14.4 |
| spans/Spans.cs | 693 | 29/29 | 178 | 86 | 7 | option 3 | 31 partitions, 195 nodes, 9 phis; 27 versions, 6 params, 12 edge args, 85 consumers | 5542 | 83 | 506 | 238.7 | 180 | 7 | 3.56 | 3.43 | 17.5 |
| spans/Spans.cs | 693 | 29/29 | 178 | 86 | 7 | option 2 (construction only) | 58 versions, 15 params, 30 edge args, 271 consumers | 5542 | 75 | 424 | 209.9 | - | 7 | 1.60 | 1.00 | 14.6 |
| sequences/Pipelines.cs | 674 | 8/37 | 18 | 0 | 0 | option 1 | 8 partitions, 19 nodes, 1 phis | 499 | 18 | 69 | 30.6 | 4 | 0 | - | - | 8.7 |
| sequences/Pipelines.cs | 674 | 8/37 | 18 | 0 | 0 | option 3 | 0 partitions, 0 nodes, 0 phis; 8 versions, 1 params, 2 edge args, 18 consumers | 499 | 18 | 66 | 26.7 | 4 | 0 | - | - | 8.2 |
| sequences/Pipelines.cs | 674 | 8/37 | 18 | 0 | 0 | option 2 (construction only) | 8 versions, 1 params, 2 edge args, 18 consumers | 499 | 18 | 65 | 23.1 | - | 0 | - | - | 8.2 |
| optional/Find.cs | 625 | 49/49 | 29 | 10 | 5 | option 1 | 15 partitions, 31 nodes, 2 phis | 4516 | 211 | 196 | 112.2 | 41 | 5 | 2.97 | 0.00 | 4.0 |
| optional/Find.cs | 625 | 49/49 | 29 | 10 | 5 | option 3 | 15 partitions, 31 nodes, 2 phis; 0 versions, 0 params, 0 edge args, 0 consumers | 4516 | 229 | 228 | 132.8 | 36 | 5 | 2.74 | 0.00 | 4.6 |
| optional/Find.cs | 625 | 49/49 | 29 | 10 | 5 | option 2 (construction only) | 15 versions, 2 params, 4 edge args, 29 consumers | 4516 | 275 | 224 | 109.5 | - | 5 | 2.68 | 1.00 | 4.6 |
| wide/StatementsWide.cs | 569 | 51/57 | 12 | 10 | 2 | option 1 | 10 partitions, 14 nodes, 2 phis | 8256 | 273 | 190 | 100.3 | 37 | 2 | 10.68 | 4.00 | 3.7 |
| wide/StatementsWide.cs | 569 | 51/57 | 12 | 10 | 2 | option 3 | 10 partitions, 14 nodes, 2 phis; 0 versions, 0 params, 0 edge args, 0 consumers | 8256 | 270 | 186 | 126.6 | 36 | 2 | 9.95 | 4.00 | 3.7 |
| wide/StatementsWide.cs | 569 | 51/57 | 12 | 10 | 2 | option 2 (construction only) | 10 versions, 2 params, 4 edge args, 12 consumers | 8256 | 273 | 182 | 99.1 | - | 2 | 6.03 | 1.00 | 3.6 |
| recognize/RecognizeEndianLoad.cs | 527 | 16/16 | 66 | 66 | 0 | option 1 | 16 partitions, 66 nodes, 0 phis | 3323 | 22 | 167 | 82.1 | 107 | 0 | - | - | 10.4 |
| recognize/RecognizeEndianLoad.cs | 527 | 16/16 | 66 | 66 | 0 | option 3 | 16 partitions, 66 nodes, 0 phis; 0 versions, 0 params, 0 edge args, 0 consumers | 3323 | 22 | 174 | 90.3 | 106 | 0 | - | - | 10.9 |
| recognize/RecognizeEndianLoad.cs | 527 | 16/16 | 66 | 66 | 0 | option 2 (construction only) | 16 versions, 0 params, 0 edge args, 66 consumers | 3323 | 24 | 198 | 76.7 | - | 0 | - | - | 12.4 |
| Operators.cs | 471 | 120/120 | 0 | 0 | 0 | option 1 | 0 partitions, 0 nodes, 0 phis | 2476 | 167 | 164 | 170.8 | 21 | 0 | - | - | 1.4 |
| Operators.cs | 471 | 120/120 | 0 | 0 | 0 | option 3 | 0 partitions, 0 nodes, 0 phis; 0 versions, 0 params, 0 edge args, 0 consumers | 2476 | 183 | 216 | 232.7 | 21 | 0 | - | - | 1.8 |
| Operators.cs | 471 | 120/120 | 0 | 0 | 0 | option 2 (construction only) | 0 versions, 0 params, 0 edge args, 0 consumers | 2476 | 180 | 192 | 169.9 | - | 0 | - | - | 1.6 |
| recognize/SipHash24Spelled.cs | 465 | 1/1 | 25 | 25 | 0 | option 1 | 1 partitions, 25 nodes, 0 phis | 20295 | 25 | 67 | 16.5 | 52 | 0 | - | - | 67.2 |
| recognize/SipHash24Spelled.cs | 465 | 1/1 | 25 | 25 | 0 | option 3 | 1 partitions, 25 nodes, 0 phis; 0 versions, 0 params, 0 edge args, 0 consumers | 20295 | 23 | 68 | 17.0 | 48 | 0 | - | - | 68.0 |
| recognize/SipHash24Spelled.cs | 465 | 1/1 | 25 | 25 | 0 | option 2 (construction only) | 1 versions, 0 params, 0 edge args, 25 consumers | 20295 | 24 | 74 | 13.5 | - | 0 | - | - | 74.5 |
| wide/Conversions.cs | 450 | 220/220 | 0 | 0 | 0 | option 1 | 0 partitions, 0 nodes, 0 phis | 1487 | 215 | 277 | 313.0 | 11 | 0 | - | - | 1.3 |
| wide/Conversions.cs | 450 | 220/220 | 0 | 0 | 0 | option 3 | 0 partitions, 0 nodes, 0 phis; 0 versions, 0 params, 0 edge args, 0 consumers | 1487 | 215 | 338 | 426.5 | 10 | 0 | - | - | 1.5 |
| wide/Conversions.cs | 450 | 220/220 | 0 | 0 | 0 | option 2 (construction only) | 0 versions, 0 params, 0 edge args, 0 consumers | 1487 | 211 | 288 | 311.3 | - | 0 | - | - | 1.3 |
| sequences/Iterators.cs | 414 | 18/44 | 49 | 3 | 2 | option 1 | 22 partitions, 59 nodes, 5 phis | 940 | 42 | 150 | 83.2 | 18 | 2 | 2.80 | 0.00 | 8.3 |
| sequences/Iterators.cs | 414 | 18/44 | 49 | 3 | 2 | option 3 | 6 partitions, 15 nodes, 1 phis; 16 versions, 4 params, 8 edge args, 40 consumers | 940 | 47 | 164 | 81.3 | 16 | 2 | 2.40 | 0.00 | 9.1 |
| sequences/Iterators.cs | 414 | 18/44 | 49 | 3 | 2 | option 2 (construction only) | 22 versions, 5 params, 10 edge args, 54 consumers | 940 | 41 | 159 | 70.4 | - | 2 | 1.48 | 1.00 | 8.9 |
| recognize/RecognizeBitReverse.cs | 378 | 9/9 | 0 | 0 | 0 | option 1 | 0 partitions, 0 nodes, 0 phis | 550 | 26 | 19 | 13.0 | 1 | 0 | - | - | 2.1 |
| recognize/RecognizeBitReverse.cs | 378 | 9/9 | 0 | 0 | 0 | option 3 | 0 partitions, 0 nodes, 0 phis; 0 versions, 0 params, 0 edge args, 0 consumers | 550 | 26 | 23 | 17.6 | 1 | 0 | - | - | 2.6 |
| recognize/RecognizeBitReverse.cs | 378 | 9/9 | 0 | 0 | 0 | option 2 (construction only) | 0 versions, 0 params, 0 edge args, 0 consumers | 550 | 28 | 19 | 12.9 | - | 0 | - | - | 2.1 |
| recognize/XxHash32Spelled.cs | 351 | 1/1 | 21 | 21 | 0 | option 1 | 1 partitions, 21 nodes, 0 phis | 3373 | 5 | 57 | 14.7 | 47 | 0 | - | - | 57.4 |
| recognize/XxHash32Spelled.cs | 351 | 1/1 | 21 | 21 | 0 | option 3 | 1 partitions, 21 nodes, 0 phis; 0 versions, 0 params, 0 edge args, 0 consumers | 3373 | 5 | 61 | 15.1 | 40 | 0 | - | - | 61.2 |
| recognize/XxHash32Spelled.cs | 351 | 1/1 | 21 | 21 | 0 | option 2 (construction only) | 1 versions, 0 params, 0 edge args, 21 consumers | 3373 | 5 | 62 | 12.1 | - | 0 | - | - | 62.0 |
| recognize/RecognizePopCountSwar.cs | 310 | 10/10 | 0 | 0 | 0 | option 1 | 0 partitions, 0 nodes, 0 phis | 440 | 3 | 15 | 13.7 | 1 | 0 | - | - | 1.5 |
| recognize/RecognizePopCountSwar.cs | 310 | 10/10 | 0 | 0 | 0 | option 3 | 0 partitions, 0 nodes, 0 phis; 0 versions, 0 params, 0 edge args, 0 consumers | 440 | 3 | 16 | 17.9 | 1 | 0 | - | - | 1.6 |
| recognize/RecognizePopCountSwar.cs | 310 | 10/10 | 0 | 0 | 0 | option 2 (construction only) | 0 versions, 0 params, 0 edge args, 0 consumers | 440 | 3 | 14 | 13.4 | - | 0 | - | - | 1.4 |
| resources/Scopes.cs | 310 | 10/23 | 28 | 12 | 7 | option 1 | 27 partitions, 53 nodes, 0 phis | 1492 | 7 | 153 | 71.2 | 35 | 7 | 1.43 | 1.14 | 15.3 |
| resources/Scopes.cs | 310 | 10/23 | 28 | 12 | 7 | option 3 | 20 partitions, 44 nodes, 0 phis; 7 versions, 0 params, 0 edge args, 9 consumers | 1492 | 7 | 151 | 72.5 | 31 | 7 | 1.27 | 1.14 | 15.1 |
| resources/Scopes.cs | 310 | 10/23 | 28 | 12 | 7 | option 2 (construction only) | 27 versions, 0 params, 0 edge args, 53 consumers | 1492 | 6 | 146 | 65.5 | - | 7 | 0.36 | 1.00 | 14.6 |
| pointers/Pointers.cs | 308 | 24/24 | 109 | 1 | 0 | option 1 | 25 partitions, 129 nodes, 4 phis | 2181 | 16 | 196 | 125.8 | 20 | 0 | - | - | 8.2 |
| pointers/Pointers.cs | 308 | 24/24 | 109 | 1 | 0 | option 3 | 1 partitions, 17 nodes, 0 phis; 24 versions, 4 params, 8 edge args, 108 consumers | 2181 | 12 | 186 | 103.6 | 19 | 0 | - | - | 7.7 |
| pointers/Pointers.cs | 308 | 24/24 | 109 | 1 | 0 | option 2 (construction only) | 25 versions, 4 params, 8 edge args, 125 consumers | 2181 | 14 | 174 | 90.8 | - | 0 | - | - | 7.2 |
| recognize/RecognizeEndianStore.cs | 275 | 11/11 | 38 | 0 | 38 | option 1 | 11 partitions, 38 nodes, 0 phis | 1836 | 3 | 107 | 56.1 | 4 | 38 | 0.45 | 0.71 | 9.7 |
| recognize/RecognizeEndianStore.cs | 275 | 11/11 | 38 | 0 | 38 | option 3 | 11 partitions, 38 nodes, 0 phis; 0 versions, 0 params, 0 edge args, 0 consumers | 1836 | 3 | 105 | 60.7 | 4 | 38 | 0.39 | 0.71 | 9.5 |
| recognize/RecognizeEndianStore.cs | 275 | 11/11 | 38 | 0 | 38 | option 2 (construction only) | 11 versions, 0 params, 0 edge args, 38 consumers | 1836 | 3 | 89 | 51.6 | - | 38 | 0.08 | 1.00 | 8.1 |
| wide/Library.cs | 264 | 83/83 | 0 | 0 | 0 | option 1 | 0 partitions, 0 nodes, 0 phis | 1178 | 24 | 45 | 105.9 | 5 | 0 | - | - | 0.5 |
| wide/Library.cs | 264 | 83/83 | 0 | 0 | 0 | option 3 | 0 partitions, 0 nodes, 0 phis; 0 versions, 0 params, 0 edge args, 0 consumers | 1178 | 42 | 55 | 140.9 | 6 | 0 | - | - | 0.7 |
| wide/Library.cs | 264 | 83/83 | 0 | 0 | 0 | option 2 (construction only) | 0 versions, 0 params, 0 edge args, 0 consumers | 1178 | 22 | 54 | 109.8 | - | 0 | - | - | 0.6 |
| functions/Closures.cs | 259 | 8/22 | 12 | 1 | 1 | option 1 | 8 partitions, 13 nodes, 0 phis | 212 | 3 | 39 | 28.9 | 9 | 1 | 2.55 | 0.00 | 4.8 |
| functions/Closures.cs | 259 | 8/22 | 12 | 1 | 1 | option 3 | 3 partitions, 4 nodes, 0 phis; 5 versions, 0 params, 0 edge args, 9 consumers | 212 | 3 | 37 | 28.9 | 8 | 1 | 2.40 | 0.00 | 4.7 |
| functions/Closures.cs | 259 | 8/22 | 12 | 1 | 1 | option 2 (construction only) | 8 versions, 0 params, 0 edge args, 13 consumers | 212 | 2 | 40 | 25.2 | - | 1 | 2.00 | 1.00 | 5.0 |
| Arrays.cs | 236 | 21/21 | 44 | 23 | 19 | option 1 | 19 partitions, 50 nodes, 6 phis | 2220 | 10 | 104 | 87.1 | 62 | 19 | 1.40 | 2.58 | 5.0 |
| Arrays.cs | 236 | 21/21 | 44 | 23 | 19 | option 3 | 19 partitions, 50 nodes, 6 phis; 0 versions, 0 params, 0 edge args, 0 consumers | 2220 | 20 | 112 | 95.9 | 67 | 19 | 1.43 | 2.58 | 5.3 |
| Arrays.cs | 236 | 21/21 | 44 | 23 | 19 | option 2 (construction only) | 19 versions, 6 params, 12 edge args, 44 consumers | 2220 | 11 | 128 | 82.0 | - | 19 | 0.23 | 1.00 | 6.1 |
| interop/Missing.cs | 0 | 0/0 | 0 | 0 | 0 | option 1 | - | 0 | 0 | 2 | 0.1 | 0 | 0 | - | - | 0.0 |
| interop/Missing.cs | 0 | 0/0 | 0 | 0 | 0 | option 3 | - | 0 | 0 | 1 | 0.1 | 0 | 0 | - | - | 0.0 |
| interop/Missing.cs | 0 | 0/0 | 0 | 0 | 0 | option 2 (construction only) | - | 0 | 0 | 1 | 0.1 | 0 | 0 | - | - | 0.0 |

## Totals

| Option | Build µs (sum of medians) | Allocated KB | Clobber queries µs | Removal µs | Stores removed | µs per removal | Touched per removal |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| option 1 | 3178 | 2278.0 | 786 | 280 | 83 | 3.38 | 1.41 |
| option 3 | 3501 | 2692.6 | 757 | 269 | 83 | 3.25 | 1.41 |
| option 2 (construction only) | 3488 | 2125.4 | 0 | 211 | 83 | 2.54 | 1.00 |

## Precision of ClobberingAccess against brute-force store reachability

| Fixture | Option | Load accesses | Exact | Conservative | Unsound | Answer is a phi | Walk-limit hits | Exact by the defining access alone |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| wide/OperatorsWide.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| wide/OperatorsWide.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| collections/Collections.cs | option 1 | 2 | 2 | 0 | 0 | 0 | 0 | 2 |
| collections/Collections.cs | option 3 | 2 | 2 | 0 | 0 | 0 | 0 | 2 |
| spans/Spans.cs | option 1 | 86 | 86 | 0 | 0 | 0 | 0 | 85 |
| spans/Spans.cs | option 3 | 86 | 86 | 0 | 0 | 0 | 0 | 85 |
| sequences/Pipelines.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| sequences/Pipelines.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| optional/Find.cs | option 1 | 10 | 10 | 0 | 0 | 2 | 0 | 10 |
| optional/Find.cs | option 3 | 10 | 10 | 0 | 0 | 2 | 0 | 10 |
| wide/StatementsWide.cs | option 1 | 10 | 10 | 0 | 0 | 2 | 0 | 10 |
| wide/StatementsWide.cs | option 3 | 10 | 10 | 0 | 0 | 2 | 0 | 10 |
| recognize/RecognizeEndianLoad.cs | option 1 | 66 | 66 | 0 | 0 | 0 | 0 | 66 |
| recognize/RecognizeEndianLoad.cs | option 3 | 66 | 66 | 0 | 0 | 0 | 0 | 66 |
| Operators.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| Operators.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| recognize/SipHash24Spelled.cs | option 1 | 25 | 25 | 0 | 0 | 0 | 0 | 25 |
| recognize/SipHash24Spelled.cs | option 3 | 25 | 25 | 0 | 0 | 0 | 0 | 25 |
| wide/Conversions.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| wide/Conversions.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| sequences/Iterators.cs | option 1 | 3 | 3 | 0 | 0 | 1 | 0 | 3 |
| sequences/Iterators.cs | option 3 | 3 | 3 | 0 | 0 | 1 | 0 | 3 |
| recognize/RecognizeBitReverse.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| recognize/RecognizeBitReverse.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| recognize/XxHash32Spelled.cs | option 1 | 21 | 21 | 0 | 0 | 0 | 0 | 21 |
| recognize/XxHash32Spelled.cs | option 3 | 21 | 21 | 0 | 0 | 0 | 0 | 21 |
| recognize/RecognizePopCountSwar.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| recognize/RecognizePopCountSwar.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| resources/Scopes.cs | option 1 | 12 | 12 | 0 | 0 | 0 | 0 | 12 |
| resources/Scopes.cs | option 3 | 12 | 12 | 0 | 0 | 0 | 0 | 12 |
| pointers/Pointers.cs | option 1 | 1 | 1 | 0 | 0 | 0 | 0 | 1 |
| pointers/Pointers.cs | option 3 | 1 | 1 | 0 | 0 | 0 | 0 | 1 |
| recognize/RecognizeEndianStore.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| recognize/RecognizeEndianStore.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| wide/Library.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| wide/Library.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| functions/Closures.cs | option 1 | 1 | 1 | 0 | 0 | 0 | 0 | 1 |
| functions/Closures.cs | option 3 | 1 | 1 | 0 | 0 | 0 | 0 | 1 |
| Arrays.cs | option 1 | 23 | 23 | 0 | 0 | 4 | 0 | 23 |
| Arrays.cs | option 3 | 23 | 23 | 0 | 0 | 4 | 0 | 23 |
| interop/Missing.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| interop/Missing.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| collections/WordFrequency.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| collections/WordFrequency.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| pointers/Fnv1aPointer.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| pointers/Fnv1aPointer.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| records/Geometry.cs | option 1 | 6 | 6 | 0 | 0 | 1 | 0 | 5 |
| records/Geometry.cs | option 3 | 6 | 6 | 0 | 0 | 1 | 0 | 5 |
| records/U128.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| records/U128.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| references/StorageReferences.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| references/StorageReferences.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| spans/Adler32Span.cs | option 1 | 2 | 2 | 0 | 0 | 0 | 0 | 2 |
| spans/Adler32Span.cs | option 3 | 2 | 2 | 0 | 0 | 0 | 0 | 2 |
| spans/MemoryHolder.cs | option 1 | 17 | 17 | 0 | 0 | 0 | 0 | 17 |
| spans/MemoryHolder.cs | option 3 | 17 | 17 | 0 | 0 | 0 | 0 | 17 |
| spike: alias/AliasCases.cs | option 1 | 14 | 14 | 0 | 0 | 1 | 0 | 10 |
| spike: alias/AliasCases.cs | option 3 | 14 | 14 | 0 | 0 | 1 | 0 | 10 |

## Store forwarding

| Fixture | Option | Loads | Forwarded | Memory-form updates | Version updates | Oracle disagreements | µs (median of 10) |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| wide/OperatorsWide.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 80 |
| wide/OperatorsWide.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 67 |
| collections/Collections.cs | option 1 | 2 | 0 | 0 | 0 | 0 | 18 |
| collections/Collections.cs | option 3 | 2 | 0 | 0 | 0 | 0 | 17 |
| spans/Spans.cs | option 1 | 43 | 1 | 1 | 0 | 0 | 252 |
| spans/Spans.cs | option 3 | 43 | 1 | 1 | 0 | 0 | 217 |
| sequences/Pipelines.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 2 |
| sequences/Pipelines.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 2 |
| optional/Find.cs | option 1 | 9 | 0 | 0 | 0 | 0 | 41 |
| optional/Find.cs | option 3 | 9 | 0 | 0 | 0 | 0 | 33 |
| wide/StatementsWide.cs | option 1 | 10 | 0 | 0 | 0 | 0 | 40 |
| wide/StatementsWide.cs | option 3 | 10 | 0 | 0 | 0 | 0 | 32 |
| recognize/RecognizeEndianLoad.cs | option 1 | 66 | 0 | 0 | 0 | 0 | 114 |
| recognize/RecognizeEndianLoad.cs | option 3 | 66 | 0 | 0 | 0 | 0 | 113 |
| Operators.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 19 |
| Operators.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 17 |
| recognize/SipHash24Spelled.cs | option 1 | 25 | 0 | 0 | 0 | 0 | 48 |
| recognize/SipHash24Spelled.cs | option 3 | 25 | 0 | 0 | 0 | 0 | 46 |
| wide/Conversions.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 26 |
| wide/Conversions.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 17 |
| sequences/Iterators.cs | option 1 | 3 | 0 | 0 | 0 | 0 | 13 |
| sequences/Iterators.cs | option 3 | 3 | 0 | 0 | 0 | 0 | 13 |
| recognize/RecognizeBitReverse.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 1 |
| recognize/RecognizeBitReverse.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 1 |
| recognize/XxHash32Spelled.cs | option 1 | 21 | 0 | 0 | 0 | 0 | 35 |
| recognize/XxHash32Spelled.cs | option 3 | 21 | 0 | 0 | 0 | 0 | 35 |
| recognize/RecognizePopCountSwar.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 1 |
| recognize/RecognizePopCountSwar.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 1 |
| resources/Scopes.cs | option 1 | 10 | 1 | 1 | 0 | 0 | 32 |
| resources/Scopes.cs | option 3 | 10 | 1 | 1 | 0 | 0 | 30 |
| pointers/Pointers.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 8 |
| pointers/Pointers.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 7 |
| recognize/RecognizeEndianStore.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 3 |
| recognize/RecognizeEndianStore.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 3 |
| wide/Library.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 8 |
| wide/Library.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 9 |
| functions/Closures.cs | option 1 | 1 | 0 | 0 | 0 | 0 | 4 |
| functions/Closures.cs | option 3 | 1 | 0 | 0 | 0 | 0 | 3 |
| Arrays.cs | option 1 | 23 | 5 | 5 | 0 | 0 | 90 |
| Arrays.cs | option 3 | 23 | 5 | 5 | 0 | 0 | 87 |
| interop/Missing.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| interop/Missing.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| collections/WordFrequency.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| collections/WordFrequency.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| pointers/Fnv1aPointer.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| pointers/Fnv1aPointer.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| records/Geometry.cs | option 1 | 6 | 1 | 1 | 0 | 0 | 27 |
| records/Geometry.cs | option 3 | 6 | 1 | 1 | 0 | 0 | 27 |
| records/U128.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| records/U128.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| references/StorageReferences.cs | option 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| references/StorageReferences.cs | option 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| spans/Adler32Span.cs | option 1 | 1 | 0 | 0 | 0 | 0 | 4 |
| spans/Adler32Span.cs | option 3 | 1 | 0 | 0 | 0 | 0 | 4 |
| spans/MemoryHolder.cs | option 1 | 13 | 0 | 0 | 0 | 0 | 33 |
| spans/MemoryHolder.cs | option 3 | 13 | 0 | 0 | 0 | 0 | 33 |
| spike: alias/AliasCases.cs | option 1 | 14 | 11 | 11 | 0 | 0 | 96 |
| spike: alias/AliasCases.cs | option 3 | 14 | 11 | 11 | 0 | 0 | 91 |

## Functions not converted (by reason)

- IrForEachCollection: 16
- IrForEachSequence: 18
- IrLambda: 40
- IrRef: 9
- IrRefLoad: 3
- IrStep of a place: 6
- IrTry: 19
- IrUsing: 9

## Lines of code

| File | Role | Non-blank lines |
| --- | --- | ---: |
| Accesses.cs | shared: the accesses of #2216 per DIR instruction | 84 |
| Cfg.cs | shared: dominators and frontiers | 118 |
| MemorySsa.cs | options 1 and 3: partitions, construction, walker, removal | 331 |
| Versions.cs | options 3 and 2: version threading | 63 |
| Forwarding.cs | the store-forwarding pass, the same for options 1 and 3 | 56 |
| BruteForce.cs | the oracle | 40 |
