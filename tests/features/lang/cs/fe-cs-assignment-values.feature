@Layer.core
Feature: Assignments whose value is used in C# sources
  The C# frontend turns a chain of assignments into one store after the other, and refuses an assignment
  C# may not evaluate in front of the statement it stands in (#3017, #3859).

  Scenario: A chain is one store after the other in Python
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(byte[] a) { a[0] = a[1] = 7; return a[0]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "    a[1] = 7"
    And the file "out/snippet.py" contains "    a[0] = 7"

  @EndToEnd
  Scenario: A shift in the condition of a loop gives what .NET gives
    Given the C# method "public static int F(int v) { var n = 0; while ((v >>= 1) != 0) ++n; return n; }"
    When it is translated and node calls F(200)
    Then the result is 7

  @EndToEnd
  Scenario: An element assigned inside a condition gives what .NET gives
    Given the C# method "public static int F(int v) { var a = new int[] { 1, 2 }; if ((a[1] += v) > 5) return a[1] * 10; return a[1]; }"
    When it is translated and node calls F(4)
    Then the result is 60

  Scenario: An element assigned only sometimes is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static bool F(int[] a, bool c) { return c && (a[0] = 2) > 1; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "SimpleAssignmentExpression"
