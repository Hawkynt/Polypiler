@Layer.core
Feature: Elements counted from the end in C# sources
  The C# frontend imports x[^n] of an array, a view, a list or a string as the element at the length less n,
  read or written; what cannot be evaluated twice is refused where the element is read (#3143).

  Scenario: The last element of a list is read
    Given the file "Snippet.cs" with content "using System.Collections.Generic; public static class Snippet { public static int F(int i) { var s = new List<int>(); s.Add(3); s.Add(i); return s[^1]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "s.Count - 1"

  Scenario: The last element of an array is written
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int i) { var a = new int[4]; a[^1] = i; a[^1] += 2; return a[3]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "a.Length - 1"

  Scenario: The last element of what a call returns is refused
    Given the file "Snippet.cs" with content "public static class Snippet { static int[] G(int i) => new int[i]; public static int F(int i) => G(i)[^1]; }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "an index from the end of an expression that is not a variable"
