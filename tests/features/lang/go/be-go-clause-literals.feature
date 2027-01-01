@EndToEnd @Layer.go
Feature: Go backend: literals in the clause of a statement
  Go reads the brace behind a type name in the clause of an if, a for or a switch as the start of the block, so a
  literal there stands in parentheses.

  Scenario Outline: Every call gives what .NET gives
    Given the C# methods that compare tuples with literals
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A literal a call takes in a condition has no parentheses of its own
    Given the C# source "public static class S { static bool Is((int, int) t) => t.Item1 > 3; public static int F(int n) { if (Is((n, 2))) return 7; return 0; } }"
    When they are translated to Go for "go1.27"
    Then the package contains "if is(TupleI32I32{Item1: n, Item2: 2}) {"
