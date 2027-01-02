@EndToEnd @Layer.go
Feature: Go backend: loops no step of which sees a change
  A checked loop traps in .NET at the step behind a change of the collection. Where the loop is left behind the change,
  or the functions it calls change nothing, it is a loop of Go; any other stays refused.

  Scenario Outline: Every call gives what .NET gives
    Given the C# methods that change a list and leave the loop
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: A loop over a copy may change what was copied
    Given the C# methods that walk a copy and change the list
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A loop that goes on behind a change is refused
    Given the C# source "public static class S { public static int F(System.Collections.Generic.List<int> l) { foreach (var x in l) if (x > 3) l.Add(x); return l.Count; } }"
    When their translation to Go for "go1.27" is refused
    Then the refusal contains "PLY2160"

  Scenario: A list a field holds may be the one that is filled
    Given the C# source "public static class S { static System.Collections.Generic.List<int> _k; public static int F() { var r = new System.Collections.Generic.List<int>(); _k = r; foreach (var x in _k) r.Add(x); return r.Count; } }"
    When their translation to Go for "go1.27" is refused
    Then the refusal contains "PLY2160"

  Scenario Outline: A list only the function has is not changed by what the loop calls
    Given the C# methods that loop over a list of their own
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |
