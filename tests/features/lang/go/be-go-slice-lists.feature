@EndToEnd @Layer.go
Feature: Go backend: lists that are slice variables
  A variable that only ever names the list made for it is the slice itself, and its address the list to every other
  holder. What the package gives is what .NET gives, of the C# compiler's build of the same source.

  Scenario Outline: Lists of a function give what .NET gives
    Given the C# methods of the slice lists
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A list built and returned as an array is a slice
    Given the C# source "public static class S { public static int[] F(int n) { var l = new System.Collections.Generic.List<int>(); for (var i = 0; i < n; ++i) l.Add(i * i); return l.ToArray(); } }"
    When they are translated to Go for "go1.27"
    Then the package contains "l := []int32{}"
    And the package contains "return l"
    And the package does not contain "slices.Clone"

  Scenario: A variable that gets another list stays a pointer
    Given the C# source "public static class S { public static int F(int n) { var l = new System.Collections.Generic.List<int>(); var k = l; if (n > 0) l = new System.Collections.Generic.List<int>(); l.Add(n); return k.Count; } }"
    When they are translated to Go for "go1.27"
    Then the package contains "l := &[]int32{}"

  Scenario: An index outside the list but inside the capacity of its slice panics
    Given the C# methods of the slice lists
    When they are translated to Go for "go1.27"
    Then an index outside a list ends with "index out of range"
