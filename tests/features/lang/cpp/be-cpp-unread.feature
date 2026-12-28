@EndToEnd @Layer.native
Feature: C++ compiles without a warning where a variable is never read
  A variable the source writes and never reads is declared [[maybe_unused]].

  Scenario Outline: A variable that is only written
    Given the kept class "public static int F(int n) { var a = new[] { 3, 4, 5 }; var i = 0; var count = a[i++]; var part = 0; if (n > 1) { part = a[i++]; part &= 31; } return i; }"
    When the kept class is translated to C++ with "--profile <profile>"
    Then the kept C++ contains '[[maybe_unused]] std::int32_t count ='
    And the kept C++ contains '[[maybe_unused]] std::int32_t part ='
    And "F" of the kept C++ gives 2 for 2 and 1 for 0

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A variable that is read is declared as before
    Given the kept class "public static int F(int n) { var count = n * 2; count += 1; return count; }"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then the kept C++ does not contain 'maybe_unused'
    And "F" of the kept C++ gives 7 for 3 and 1 for 0
