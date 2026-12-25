@Layer.core
Feature: Arrays of truth values in C# sources
  The C# frontend imports bool[] wherever an array of numbers may stand, and Array.Fill and
  Array.Clear of a whole one; the other block operations are refused by name (#3194).

  Scenario: A marker array is written as one
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(int n) { var seen = new bool[n]; Array.Fill(seen, true); seen[0] = false; var c = 0; foreach (var s in seen) if (s) ++c; return c; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "new bool[n]"

  Scenario: A copy of truth values is refused by name
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static void F(bool[] a, bool[] b) { Array.Copy(a, b, 2); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "Array.Copy of bool[]"
