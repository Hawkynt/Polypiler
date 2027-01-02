@EndToEnd @Layer.native
Feature: C++ compiles without a warning where a variable is never read
  A variable the source writes and never reads is declared [[maybe_unused]]. What nothing needs is not written.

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

  Scenario Outline: What nothing needs is not written
    Given the kept class "public const int Passes = 7; private const string Hidden = "h"; private static readonly int[] Steps = { 8, 4 }; private static int _count = 5; public static int F(int n) { n = n; _count = _count; var all = new System.Collections.Generic.List<int>(Steps.Length); all.Add(n * Passes); return all[0] + Steps[n & 1] + _count + G(new byte[] { 1 }); } public static int G(byte[] data) { var made = new System.Collections.Generic.List<int>(data.Length); made.Add(data[0]); return made[0]; }"
    When the kept class is translated to C++ with "--profile <profile>"
    Then the kept C++ does not contain 'ply_c_passes'
    And the kept C++ does not contain 'ply_c_hidden'
    And the kept C++ contains 'ply_c_steps = {8u, 4u};'
    And the kept C++ does not contain 'n = n;'
    And the kept C++ does not contain 'ply_g_count = ply_g_count;'
    And the kept C++ contains 'static_cast<void>(data.size());'
    And "F" of the kept C++ gives 17 for 1 and 28 for 2
    And clang++ takes the kept C++ without a warning

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A constant the C++ names stays
    Given the kept class "private static readonly string[] Names = { "a", "bcd" }; public static int F(int n) => Names[n & 1].Length;"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then the kept C++ contains 'ply_c_names = '
    And "F" of the kept C++ gives 1 for 2 and 3 for 1
    And clang++ takes the kept C++ without a warning
