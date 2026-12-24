@Layer.core
Feature: Guards of ArgumentOutOfRangeException in C# sources
  The C# frontend writes ArgumentOutOfRangeException.ThrowIfNegative and its siblings as the check they
  make, and refuses them on operands their comparison is no operator for (#2923).

  Scenario: A guard is the check it makes in Python
    Given the file "Snippet.cs" with content "public static class Snippet { public static int Half(int n) { System.ArgumentOutOfRangeException.ThrowIfNegative(n); return n / 2; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "if n < 0:"

  Scenario: A guard of a floating-point number is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static double F(double n) { System.ArgumentOutOfRangeException.ThrowIfNegative(n); return n; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "ArgumentOutOfRangeException.ThrowIfNegative on f64"
