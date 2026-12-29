@EndToEnd @Layer.native
Feature: C++ clamps and rounds to digits
  Math.Clamp is std::clamp where the bounds are constants the right way round, and a function that tests them elsewhere.

  Scenario Outline: A number within constant bounds
    Given the kept class "public static int F(int n) => (int)Math.Clamp((n - 2) * 100.5, 0.0, 255.0) + Math.Clamp(n, 1, 9);"
    When the kept class is translated to C++ with "--profile <profile>"
    Then the kept C++ contains 'std::clamp<double>('
    And the kept C++ contains 'std::clamp<std::int32_t>(n, 1, 9)'
    And "F" of the kept C++ gives 103 for 3 and 264 for 12

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A number rounded to digits
    Given the kept class "public static int F(int n) => (int)(Math.Round(n / 8.0, 2) * 1000) + (int)(Math.Round(n / 8.0, 2, MidpointRounding.AwayFromZero) * 1000);"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then "F" of the kept C++ gives 250 for 1 and 760 for 3

  Scenario: A low bound above the high one is an exception
    Given the kept class "public static int F(int n) { try { return (int)Math.Clamp(5.0, n, 3.0); } catch (ArgumentException) { return 77; } }"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then the kept C++ does not contain 'std::clamp'
    And "F" of the kept C++ gives 3 for 1 and 77 for 4
