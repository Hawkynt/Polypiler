@Layer.core
Feature: Operators on truth values that evaluate both operands in C# sources
  The C# frontend imports &, | and ^ of truth values and their assignments (#3195).

  Scenario: A flag gathered over a loop is written with the logical operator
    Given the file "Snippet.cs" with content "public static class Snippet { public static bool F(int[] a, int k) { var same = true; foreach (var v in a) same &= v == k; return same; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "same && (v == k)"

  Scenario: Truth values that may be missing are refused by name
    Given the file "Snippet.cs" with content "public static class Snippet { public static bool? F(bool? a, bool? b) => a & b; }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "BitwiseAndExpression on bool? and bool?"
