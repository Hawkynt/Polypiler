Feature: O0030 in the C#, Rust and Perl backends

  The legalizations of C#, Rust and Perl run O0030 as Python's does (#2673): JavaScript arithmetic
  that only ever holds whole numbers below 2^53 is computed in 32-bit and 64-bit integers, and a
  function whose results are such numbers gains an integer copy that the integral calls call. Where a
  value may be a negative zero it stays a double. The scenarios run the translation with the
  toolchain of the target and compare with the floats of the source for i from -3 to 40.

  Background:
    Given the JavaScript
      """
      const T = [3, 1, 4, 1, 5, 9, 2, 6, 5, 3, 5, 8, 9, 7, 9, 3, 2];
      function a(i) { return (i * 13 + 16) % 17; }
      export function f(i) { i = i | 0; return T[a(i + 9)]; }
      export function g(x) { const p = (x | 0) % 17; return 1 / p; }
      """

  @EndToEnd @Layer.core
  Scenario: An index of whole numbers is integer arithmetic in C#
    When it is translated to csharp
    Then the index is computed by the integer copy a$integral
    And no float-to-int conversion is emitted for it
    And the translation runs and returns the original's value for i from -3 to 40

  @EndToEnd @Layer.rust
  Scenario: An index of whole numbers is integer arithmetic in Rust
    When it is translated to rust
    Then the index is computed by the integer copy a$integral
    And no float-to-int conversion is emitted for it
    And the translation runs and returns the original's value for i from -3 to 40

  @EndToEnd @Layer.pyperl
  Scenario: An index of whole numbers is integer arithmetic in Perl
    When it is translated to perl
    Then the index is computed by the integer copy a$integral
    And no float-to-int conversion is emitted for it
    And the translation runs and returns the original's value for i from -3 to 40

  @Layer.core
  Scenario: A value that may be negative zero stays a float
    When it is translated to csharp
    Then p of g stays a double
