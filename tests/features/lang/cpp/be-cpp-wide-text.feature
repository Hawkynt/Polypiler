@EndToEnd @Layer.native
Feature: C++ keeps every UTF-16 code unit of a string
  A std::string holds a unit in each byte. Where a unit of a module may be above U+00FF its strings are
  std::u16string, so that no unit is cut.

  Scenario Outline: A string made of a unit above U+00FF
    Given the kept class "public static int F(int n) { var a = new char[] { (char)(n + 65530) }; var s = new string(a); return s[0]; }"
    When the kept class is translated to C++ with "--profile <profile>"
    Then "F" of the kept C++ gives 65533 for 3 and 65530 for 0

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A unit above U+00FF is not found as its low byte
    Given the kept class "public static int F(int n) { var s = (char)(n + 65) + "A"; return s.IndexOf((char)(n + 0x141)); }"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then "F" of the kept C++ gives -1 for 3 and -1 for 0

  Scenario: The message of an exception comes back unit by unit
    Given the kept class "public static int F(int n) { try { throw new System.InvalidOperationException("x" + (char)(n + 0x20AC)); } catch (System.InvalidOperationException e) { return e.Message[1]; } }"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then "F" of the kept C++ gives 8367 for 3 and 8364 for 0

  Scenario: A module whose units are bytes keeps std::string
    Given the kept class "public static int F(int n) { var a = new char[2]; a[0] = (char)(byte)n; a[1] = 'x'; var s = new string(a); return s[0] * 10 + s.Length; }"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then the kept C++ does not contain 'u16string'
    And "F" of the kept C++ gives 32 for 3 and 2 for 0

  Scenario: A text that is only carried is UTF-8 and leaves the module its bytes
    Given the kept class "public static int F(int n) { var icon = n > 2 ? "\u20AC" : "x"; var all = new System.Collections.Generic.List<string>(); all.Add(icon + n); return icon == "x" ? 1 : all.Count + 1; }"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then the kept C++ does not contain 'u16string'
    And the kept C++ contains '\342\202\254'
    And "F" of the kept C++ gives 2 for 3 and 1 for 0
