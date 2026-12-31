@EndToEnd @Layer.go
Feature: Go backend: dictionaries in the order of .NET's slots
  A dictionary or a set that lost a key puts the next one into the slot freed last, and a loop shows it. What the
  package gives is what .NET gives, of the C# compiler's build of the same source.

  Scenario Outline: Every call gives what .NET gives
    Given the C# methods that remove from dictionaries and sets
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A dictionary nothing is removed from keeps the order of insertion
    Given the C# source "public static class S { public static int F(int n) { var d = new System.Collections.Generic.Dictionary<int, int>(); d[n] = 1; var s = 0; foreach (var k in d.Keys) s += k; return s; } }"
    When they are translated to Go for "go1.27"
    Then the package contains "plyOrderedMap"
    And the package does not contain "plySlotMap"
