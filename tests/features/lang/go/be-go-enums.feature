@EndToEnd @Layer.go
Feature: Go backend: operations on enums
  The text of an enum value, its flags and its members are Go functions over the integers of the enum. What the
  package gives is what .NET gives, of the C# compiler's build of the same source.

  Scenario Outline: The operations on enums give what .NET gives
    Given the C# enums
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: The text of a value is a switch over the members
    Given the C# source "public static class S { public enum Color : byte { Red, Green = 5 } public static string F(Color c) => c.ToString(); }"
    When it is translated to Go for "go1.27"
    Then the package contains "return plyTextOfColor(c)"
    And the package does not contain "map["

  Scenario: A flag of one bit is a test of the bit
    Given the C# source "public static class S { [System.Flags] public enum Mode : byte { None, Read = 1, Write = 2 } public static bool F(Mode m) => m.HasFlag(Mode.Write); }"
    When it is translated to Go for "go1.27"
    Then the package contains "return m&2 != 0"

  Scenario: The member a text names is found by a switch
    Given the C# source "public static class S { public enum Color : byte { Red, Green = 5 } public static Color F(string text) => (Color)System.Enum.Parse(typeof(Color), text); }"
    When it is translated to Go for "go1.27"
    Then the package contains "return plyParseColor(text)"
    And the package does not contain "map["

  Scenario: A name no member has is refused at run time
    Given the C# enums
    When they are translated to Go for "go1.27"
    Then the call of "ParseColor" with "Purple" ends with "unknown name"
