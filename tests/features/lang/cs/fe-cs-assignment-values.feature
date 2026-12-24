@Layer.core
Feature: Assignments whose value is used in C# sources
  The C# frontend turns a chain of assignments into one store after the other, and refuses an assignment
  to anything but a variable inside a larger expression (#3017).

  Scenario: A chain is one store after the other in Python
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(byte[] a, int i) { a[i] = a[i + 1] = 7; return a[0]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "    a[i + 1] = 7"
    And the file "out/snippet.py" contains "    a[i] = 7"

  Scenario: An element assigned inside a sum is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int[] a) { return 1 + (a[0] = 2); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "SimpleAssignmentExpression"
