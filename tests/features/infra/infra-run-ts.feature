@EndToEnd @Layer.js
Feature: TypeScript toolchain runner

  The TypeScript runner compiles TypeScript as written with the locked tsc and runs it on the locked
  node, through a driver generated for one export and signature; the images it compares are written
  by hand.

  Scenario: A fixture is compiled, executed and matches its vectors
    Given the fixture "adler32.ts" exporting "adler32(data: Uint8Array): number" with the supplied signature "(data: bytes in) -> u32"
    And the vector file "adler32.vectors.json" with the inputs "", "abc" and "Wikipedia" as bytes images
    When RunVectors compiles it with typescript and executes it on node
    Then the comparison report lists 3 vectors, 3 equal, 0 mismatches
    And the actual output images are 01000000, 27014d02 and 9803e611

  Scenario: One exported function is executed on a list of argument tuples
    Given the compiled module of "export function add(a: number, b: number): number { return a + b; }" with the derived signature "(a: f64 in, b: f64 in) -> f64"
    When ExecuteFunction runs "add" on the tuples (0.1, 0.2), (-0, 0) and (2147483647, 1)
    Then it returns 3 outcomes in call order
    And the output images are 343333333333d33f, 0000000000000000 and 000000000000e041

  Scenario: A number is transported at the integer width the signature names
    Given the compiled module of "export function mix(x: number, k: number): number { return (Math.imul(x ^ k, 0x9E3779B1)) >>> 0; }" with the supplied signature "(x: u32 in, k: u32 in) -> u32"
    When ExecuteFunction runs "mix" on the image 0100000000000000
    Then the image is b179379e

  Scenario: A thrown error is a result, not a crash
    Given the compiled module of "export function f(n: number): Uint8Array { return new Uint8Array(n); }" with the supplied signature "(n: i32 in) -> bytes"
    When ExecuteFunction runs "f" on the images 02000000 and ffffffff
    Then outcome 0 is the image 020000000000
    And outcome 1 is the trap line "!invalid-argument RangeError"

  Scenario: A wrong expectation is reported as a mismatch
    Given the fixture "adler32.ts" and the vector file "mismatch.vectors.json" expecting 9903e611 for "Wikipedia"
    When RunVectors runs
    Then it fails with PLY0051 and the case detail PLY1994 naming expected 300286873 and actual 300286872
    And the report does not say "passed"

  Scenario: A type error stops before execution
    Given the fixture "broken-types.ts" containing "export const x: number = 'a';"
    When Compile runs
    Then it fails with PLY0030 and PLY1991 carrying "TS2322" at line 1
    And node is not started

  Scenario: An endless fixture hits the time limit
    Given the fixture "spin.ts" exporting "spin" with the body "for (;;) {}"
    When ExecuteFunction runs "spin" on the empty tuple
    Then it fails with the time-limit diagnostic PLY0031 of the sandbox
    And no result is marked verified
