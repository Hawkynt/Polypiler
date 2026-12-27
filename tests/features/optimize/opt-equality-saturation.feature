@Layer.core
Feature: O0602 equality saturation

  Every pure expression region of a function becomes an e-graph that the proven rewrites grow until it
  saturates or its work budget is spent; the cheapest form under the cost profile of the target
  replaces the region (O0602, #2229, ADR 0304). The test profiles are those of
  tests/fixtures/optimize/cost: on narrow a multiplication is a helper call, on wide it is native.

  Scenario Outline: The extracted form follows the profile
    Given the C# method "static uint F(uint x) => x * 15;"
    When it is optimized for the test profile <profile> with --opt default
    Then F returns <form>

    Examples:
      | profile | form              |
      | narrow  | Sub(Shl(x, 4), x) |
      | wide    | Mul(x, 15)        |

  Scenario: A checked multiplication is not rewritten to shifts
    Given the C# method "static int G(int x) => checked(x * 15);"
    When it is optimized for narrow
    Then G still holds MulChecked

  Scenario: The result does not depend on the machine
    Given the Cipher prototype fixtures
    When they are optimized 20 times
    Then the SHA-256 of every output has one value per fixture
