@EndToEnd @Layer.go
Feature: Go backend: loops no step of which sees a change
  A checked loop traps in .NET at the step behind a change of the collection. Where the loop is left behind the change,
  or the functions it calls change nothing, it is a loop of Go; where its own statements change the list, they tell it.
  Any other stays refused.

  Scenario Outline: Every call gives what .NET gives
    Given the C# methods that change a list and leave the loop
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: A loop that changes its own list ends at the next step
    Given the C# methods that change the list they loop over
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A loop that goes on behind a change a call made is refused
    Given the C# source "public static class S { static void Grow(System.Collections.Generic.List<int> l) { l.Add(1); } public static int F(System.Collections.Generic.List<int> l) { foreach (var x in l) if (x > 3) Grow(l); return l.Count; } }"
    When their translation to Go for "go1.27" is refused
    Then the refusal contains "PLY2160"

  Scenario: A list a field holds may be the one a function fills
    Given the C# source "public static class S { static System.Collections.Generic.List<int> _k; static void Grow(int x) { _k.Add(x); } public static int F() { var r = new System.Collections.Generic.List<int>(); _k = r; foreach (var x in r) Grow(x); return r.Count; } }"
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
