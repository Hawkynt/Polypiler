@EndToEnd @Layer.go
Feature: Go backend: lists
  A list has one identity and a length every holder sees change, so it is a pointer to a slice, which
  append, the index and range work on. Node gave the values of the JavaScript functions.

  Scenario Outline: A growing array is a slice behind a pointer
    Given the JavaScript functions of the lists
    When they are translated to Go for "<profile>"
    Then the package contains "*l = append(*l, "
    And every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.21  |
      | go1.27  |

  Scenario Outline: An index outside the list panics and one inside does not
    Given the C# methods of the lists
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives, an exception as the panic of an index out of range

    Examples:
      | profile |
      | go1.18  |
      | go1.21  |
      | go1.27  |

  Scenario: A checked loop that changes its list is refused
    Given the C# source "public static class S { public static int F() { var l = new System.Collections.Generic.List<int> { 1 }; foreach (var x in l) l.Add(x); return l.Count; } }"
    When it is checked for Go
    Then it is refused with "PLY2160"

  Scenario: A map is still refused
    Given the C# source "public static class S { public static int F() { var d = new System.Collections.Generic.Dictionary<int, int>(); d[1] = 2; return d.Count; } }"
    When it is checked for Go
    Then it is refused with "PLY2150"
