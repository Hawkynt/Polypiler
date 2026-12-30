@Layer.core
Feature: Reversals in C# sources
  Array.Reverse, List<T>.Reverse and Reverse of a span are a loop that swaps the two ends (#3932).

  Scenario: An array is reversed by a loop
    Given the file "Snippet.cs" with content "using System; using System.Buffers; public static class Snippet { public static int F(int n) { var a = new int[] { 1, 2, n }; Array.Reverse(a); return a[0] * 10 + a[2]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "while ("

  Scenario: An array of arrays is refused
    Given the file "Snippet.cs" with content "using System; using System.Buffers; public static class Snippet { public static int F(int n) { var a = new int[1][]; a[0] = new int[n]; Array.Reverse(a); return 1; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "Array.Reverse on an array of arrays"
