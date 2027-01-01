# BitPerm's own test suite: what its 51 tests assert

BitPerm's README documents "51 tests across 10 sections", run by typing `runBuildingBlockTests()` into
a browser console. `tooling/bitperm/run-tests.mjs` runs that suite unmodified under `node`, in the engine
region the fixture exporter of #269 loads, and the job `layer-js` runs it on every change (#266). This
page audits what each test actually checks, at the pin
`Hawkynt/Hawkynt.github.io@b3a8a8e92cbca83475986391c3cac56f0b185d29:BitPerm/index.html` (suite at lines
839–1443). The data is `tests/fixtures/bitperm-audit/audit.json`; `BitPermAuditTests` holds it to
`tests/fixtures/bitperm/tests.json`, and the runner's `--audit` option to the tests it executed.

## Running it

```bash
node tooling/bitperm/run-tests.mjs --page <index.html> [--json <file>] [--expect-total 51] [--audit tests/fixtures/bitperm-audit/audit.json] [--no-hoist]
```

It prints `bitperm tests: <passed> passed, <failed> failed, <total> total` and exits 0 only when no test
failed, the page defines exactly the expected number of tests and, with `--audit`, every executed test
is classified and every classified test still exists. Otherwise it exits 1 with one of
`bitperm tests: expected 51 tests, the page defines <n>`, `bitperm tests: <n> failed` (followed by one
line `  ✗ <name>: <error>` per failure), `bitperm audit: test <index> '<name>' is not classified` or
`bitperm audit: classified test '<name>' no longer exists`. At the pin: 51 executed, 51 passed, 0 failed.

## Classification

- **asserting** — at least one assertion depends on a computed value; the table names one.
- **vacuous** — every assertion is constant (`assert(true, …)`, `x || true`): no input can make the
  body throw.
- **misnamed** — asserting, but the name states the opposite of what is asserted.

| Class | Tests |
| --- | --- |
| asserting | 47 |
| misnamed | 1 |
| vacuous | 3 |
| **executed** | **51** |

So 48 of the 51 tests assert something, one of them under a name that says the opposite, and 3 can
never fail. Parity claims for the migration rest on the 48, not on the documented 51.

| # | Section | Test | Line | Class | Assertion that can fail, or why none can |
| --- | --- | --- | --- | --- | --- |
| 1 | Basic Operations | shl.canRoute: bit 0->4 should be possible | 880 | asserting | `assert(BUILDING_BLOCKS.shl.canRoute(0, 4, 8), 'shl should route 0->4');` |
| 2 | Basic Operations | shl.canRoute: bit 4->0 should NOT be possible | 884 | asserting | `assert(!BUILDING_BLOCKS.shl.canRoute(4, 0, 8), 'shl cannot route right');` |
| 3 | Basic Operations | shl.apply: mask 0x0F << 4 = 0xF0 | 888 | asserting | `assertEq(BUILDING_BLOCKS.shl.apply(0x0Fn, 8, 4), 0xF0n);` |
| 4 | Basic Operations | shr.apply: mask 0xF0 >> 4 = 0x0F | 892 | asserting | `assertEq(BUILDING_BLOCKS.shr.apply(0xF0n, 8, 4), 0x0Fn);` |
| 5 | Basic Operations | rol.apply: 0x81 rol 1 in 8-bit = 0x03 | 896 | asserting | `assertEq(BUILDING_BLOCKS.rol.apply(0x81n, 8, 1), 0x03n);` |
| 6 | Basic Operations | ror.apply: 0x03 ror 1 in 8-bit = 0x81 | 900 | asserting | `assertEq(BUILDING_BLOCKS.ror.apply(0x03n, 8, 1), 0x81n);` |
| 7 | Bit Movement Tracking | shl: tracks bit movement correctly (no side effects) | 909 | asserting | `assertEq(analysis.movements.length, 3, 'Should have 3 movements');` |
| 8 | Bit Movement Tracking | shl: bits shifted out are lost (no wrap) | 919 | asserting | `assertEq(analysis.movements.length, 0, 'Bit 7 shifted out should be lost');` |
| 9 | Bit Movement Tracking | rol: tracks wrap-around correctly | 925 | asserting | `assertEq(analysis.movements.length, 1, 'Should have 1 movement');` |
| 10 | Bit Movement Tracking | rol: all bits move together (side effects expected) | 932 | asserting | `assertEq(analysis.movements.length, 3, 'All 3 bits should move');` |
| 11 | Collision Detection | mul: detects collision when multiple bits land on same position | 946 | asserting | `assert(analysis.collisions.length > 0, 'Should detect collision');` |
| 12 | Collision Detection | mul: no collision when bits spread without overlap | 959 | asserting | `assertEq(analysis.collisions.length, 0, 'Single bit should not collide with itself');` |
| 13 | Collision Detection | mul: detects carry-risk collision pattern | 967 | asserting | `assert(collision, 'Should have collision at position 4');` |
| 14 | Side Effect Detection | shl: pure shift has predictable side effects | 981 | asserting | `assertEq(analysis.movements.length, 4, 'All 4 bits should move');` |
| 15 | Side Effect Detection | bmi2: no side effects (precise bit placement) | 992 | asserting | `assertEq(analysis.movements.length, 3, 'Exactly 3 movements');` |
| 16 | Routing Report Verification | shl.findRoutings: correctly identifies routable bits | 1016 | asserting | `assert(shift4, 'Should find shift-4');` |
| 17 | Routing Report Verification | shl.findRoutings: excludes bits that cannot be routed by this shift | 1027 | asserting | `assert((shift4.mask & (1n << 5n)) === 0n, 'Shift-4 should not claim bit 5');` |
| 18 | Routing Report Verification | bmi2.findRoutings: rejects duplicate sources | 1039 | asserting | `assertEq(results.length, 0, 'Should reject duplicate sources');` |
| 19 | Routing Report Verification | bmi2.findRoutings: accepts unique sources | 1046 | asserting | `assertEq(results.length, 1, 'Should find one routing');` |
| 20 | Routing Report Verification | mul.findRoutings: avoids collision-prone patterns | 1054 | vacuous | ends in assert(true, 'Routing analysis passed'); the loop computes claimedBits, sources and uniqueSources and never checks them |
| 21 | Byte-Level Operations | pshufb: tracks byte movement correctly | 1080 | asserting | `assert(analysis.movements.some(m => m.src === i && m.dst === i + 8), `Bit ${i} should move to ${i + 8}`);` |
| 22 | Byte-Level Operations | pshufb.findRoutings: rejects non-byte-aligned permutation | 1095 | asserting | `assertEq(results.length, 0, 'Should reject non-aligned');` |
| 23 | Byte-Level Operations | rev: tracks byte reversal correctly | 1105 | asserting | `assert(analysis.movements.some(m => m.src === 0 && m.dst === 24), 'Bit 0 -> 24');` |
| 24 | Byte-Level Operations | rbit: tracks bit reversal correctly | 1115 | asserting | `assert(analysis.movements.some(m => m.src === 0 && m.dst === 7), '0 -> 7');` |
| 25 | Integration | generateAllOperations: finds correct operations | 1128 | asserting | `assert(ops.length > 0, 'Should find operations');` |
| 26 | Integration | verifyOperationReport: shl reports match reality | 1139 | asserting | `assertEq(verification.issues.length, 0, 'No issues with shl report');` |
| 27 | Solver Tests | solveExhaustive: simple shift permutation | 1151 | asserting | `assert(result !== null, 'Should find solution');` |
| 28 | Solver Tests | solveExhaustive: identity permutation (no change) | 1163 | asserting | `assert(result !== null, 'Should find solution');` |
| 29 | Solver Tests | solveExhaustive: rotation permutation | 1175 | asserting | `assert(result !== null, 'Should find solution');` |
| 30 | Solver Tests | solveExhaustive: empty permutation | 1186 | asserting | `assert(result !== null, 'Should handle empty');` |
| 31 | Solver Tests | solveExhaustive: two different shifts needed | 1198 | asserting | `assert(result !== null, 'Should find solution');` |
| 32 | Complex Permutations | mixed: some bits swap, some stay, some shift | 1214 | asserting | `assert(delta0.length > 0, 'Should find delta-0 for bit 0');` |
| 33 | Complex Permutations | duplicate: same source to multiple destinations | 1233 | asserting | `assert(delta0, 'Should find delta-0');` |
| 34 | Complex Permutations | duplicate: multiply can handle bit spreading | 1255 | asserting | `assertEq(analysis.movements.length, 2, 'Multiply by 5 spreads to 2 positions');` |
| 35 | Complex Permutations | swap: adjacent bits (hardest case) | 1266 | asserting | `assert(result !== null, 'Should find solution for swap');` |
| 36 | Complex Permutations | swap: non-adjacent bits (equidistant = 1 rotation) | 1278 | asserting | `assert(result !== null, 'Should find solution');` |
| 37 | Complex Permutations | swap: non-equidistant bits (needs 2+ ops) | 1290 | asserting | `assert(result !== null, 'Should find solution');` |
| 38 | Multiply Patterns | mul by 3 (0b11): adjacent bits set | 1306 | asserting | `assertEq(analysis.movements.length, 2, '1 bit -> 2 positions');` |
| 39 | Multiply Patterns | mul by 5 (0b101): sparse mask | 1314 | asserting | `assertEq(analysis.movements.length, 2, '1 bit -> 2 positions');` |
| 40 | Multiply Patterns | mul by 9 (0b1001): wide sparse mask | 1322 | asserting | `assertEq(analysis.movements.length, 2, '1 bit -> 2 positions');` |
| 41 | Multiply Patterns | mul by 127 (0b1111111): dense mask | 1330 | asserting | `assertEq(analysis.movements.length, 7, '1 bit -> 7 positions');` |
| 42 | Multiply Patterns | mul by 255 (0xFF): all low bits set | 1338 | asserting | `assertEq(analysis.movements.length, 8, '1 bit -> 8 positions');` |
| 43 | Multiply Patterns | mul collision: 3 * [bits 0,1] | 1344 | asserting | `assert(analysis.collisions.length > 0, 'Should detect collision');` |
| 44 | Multiply Patterns | mul no collision: 5 * [bits 0,2] | 1356 | misnamed | the name says no collision, but the test asserts that a collision exists at position 2 (assert(col, 'Collision at position 2')), which is what 5 * [bits 0,2] gives |
| 45 | Multiply Patterns | mul no collision: 9 * [bits 0,4] | 1366 | asserting | `assertEq(analysis.collisions.length, 0, 'No collision with well-spaced bits');` |
| 46 | Multiply Patterns | mul.findRoutings: handles sparse source pattern | 1375 | vacuous | its one assertion is assert(results.length > 0 || true, …), true whatever findRoutings returns |
| 47 | Multiply Patterns | mul.findRoutings: rejects collision-prone patterns | 1385 | vacuous | the loop over the results has an empty body, then assert(true, 'Collision handling checked') |
| 48 | Multiply Patterns | mul overflow: bit near top edge | 1399 | asserting | `assertEq(analysis.movements.length, 1, 'Only 1 position (other overflows)');` |
| 49 | Multiply Patterns | mul combined: 9 as (8+1) | 1407 | asserting | `assertEq(analysis.collisions.length, 0, 'Well-spaced multiplier');` |
| 50 | Multiply Patterns | mul combined: 17 (0x11) as (16+1) | 1418 | asserting | `assertEq(analysis.movements.length, 2, '2 landing positions');` |
| 51 | Multiply Patterns | mul 16-bit: larger patterns | 1426 | asserting | `assertEq(analysis.movements.length, 2, '2 landing positions');` |

Test 17 (`shl.findRoutings: excludes bits that cannot be routed by this shift`) asserts only inside
`if (shift4)`. At the pin `findRoutings` returns a shift-4 routing (mask `0x10`), so the assertion
runs; a change that dropped that routing would pass the test without checking anything.

## Further findings

These are handed to the upstream owner as text; nothing here changes the page or its tests (out of
scope of #266, see #291).

1. **The README's section table does not match the code.** The README calls section 5 "findRoutings
   Verification"; the code prints "Routing Report Verification". The README's per-section counts are
   6, 4, 4, 2, 5, 5, 2, 5, 6, 12; the code's are 6, 4, 3, 2, 5, 4, 2, 5, 6, 14. They differ in
   Collision Detection (4 vs 3), Byte-Level Operations (5 vs 4) and Multiply Patterns (12 vs 14);
   both sum to 51.
2. **The page is not standard ECMAScript as written.** `BUILDING_BLOCKS` (line 153) reads the
   `CPU_…` constants that are declared only at lines 1649–1680, so a standard engine throws
   `ReferenceError: Cannot access 'CPU_MODERN' before initialization` while loading the page
   (`run-tests.mjs --no-hoist` shows it). The page works in the browser only through its Babel
   transform. The runner, like the exporter, moves the 25 declarations to the front. Open question
   for the upstream owner: after the browser's transform, does `platforms` of each block hold the
   preset ids or `undefined`?
3. **Blocks and features no test covers:** `rlwinm`, `bfi`, `ubfx`, `andc`, `lut`, the greedy
   composite solver and every CPU preset.
4. **`mul.apply` is exercised only where an OR of shifted copies equals the product:** every
   `analyzeBitMovement(BUILDING_BLOCKS.mul.apply, …)` test moves single bits or bits too far apart
   to carry, so no test notices a difference between the two — see #531.
