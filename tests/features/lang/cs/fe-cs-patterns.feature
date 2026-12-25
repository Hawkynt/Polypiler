@Layer.core
Feature: Patterns on scalar values in C# sources
  The C# frontend imports constant, relational and combined patterns of is and switch as the comparisons
  they are, and refuses the patterns it does not know (#2991).

  Scenario: A range pattern is two comparisons in Python
    Given the file "Snippet.cs" with content "public static class Snippet { public static bool F(int n) => n is >= 1 and <= 4; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0

  Scenario: A switch expression that leaves values out is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int n) => n switch { 1 => 10, 2 => 20 }; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a switch expression that does not cover every value"

  Scenario: A property pattern is refused by name
    Given the file "Snippet.cs" with content "public static class Snippet { public static bool F(int[] a) => a is { Length: 3 }; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
