@EndToEnd @Layer.core
Feature: JavaScript frontend: branches, loops, switch and jumps
  Labelled jumps and switch sections that fall through, which the IR has no statement for (#229): a
  jump that passes an inner statement goes through a pending jump, a switch that falls through runs
  its sections in a loop of one pass. The interpreter on the import is held to node on the original.

  Scenario Outline: Loops with break and continue run as node runs them
    Given the JavaScript function F(n: int32): int32 with the body
      """
      let c = 0;
      for (var i = 0; i < n; i++) { if (i % 2 === 0) continue; if (i > 7) break; c += i; }
      return c | 0;
      """
    When the function is imported and interpreted with <n>
    Then the imported function returns <expected>
    And node returns the same for that call

    Examples:
      | n  | expected |
      | 20 | 16       |
      | 1  | 0        |
      | 0  | 0        |

  Scenario Outline: switch falls through and default may come first
    Given the JavaScript function F(x: int32): int32 with the body
      """
      let r = 0;
      switch (x) { default: r += 100; case 1: r += 1; break; case 2: r += 2; }
      return r | 0;
      """
    When the function is imported and interpreted with <x>
    Then the imported function returns <expected>
    And node returns the same for that call

    Examples:
      | x | expected |
      | 1 | 1        |
      | 2 | 2        |
      | 7 | 101      |

  Scenario: Labelled continue and break leave the right loop
    Given the JavaScript function F(n: int32): int32 with the body
      """
      let c = 0;
      outer: for (let i = 0; i < n; ++i) {
        for (let j = 0; j < n; ++j) { if (j === 2) continue outer; if (i === 3) break outer; ++c; }
      }
      return c | 0;
      """
    When the function is imported and interpreted with 5
    Then the imported function returns 6
    And node returns the same for that call
