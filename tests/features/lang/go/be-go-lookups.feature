@EndToEnd @Layer.go
Feature: Go backend: one lookup for a test and a read
  A test for a key and the reads of its value behind it hash the key once, as long as nothing changes the map or the
  key in between. What the package gives is what .NET gives, of the C# compiler's build of the same source.

  Scenario Outline: Lookups give what .NET gives
    Given the C# methods of the lookups
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: TryGetValue is the comma-ok form
    Given the C# source "public static class S { public static int F(int k) { var d = new System.Collections.Generic.Dictionary<int, int>(); d[1] = 2; if (d.TryGetValue(k, out var v)) return v + 1; return 0; } }"
    When they are translated to Go for "go1.27"
    Then the package contains "if v, ok := d[k]; ok {"
    And the package does not contain "plyMapGet"

  Scenario: A read behind a change of the map looks again
    Given the C# source "public static class S { public static int F(int k) { var d = new System.Collections.Generic.Dictionary<int, int>(); d[1] = 2; if (d.ContainsKey(k)) { d[k] = 7; return d[k]; } return 0; } }"
    When they are translated to Go for "go1.27"
    Then the package contains "return plyMapGet(d, k)"
