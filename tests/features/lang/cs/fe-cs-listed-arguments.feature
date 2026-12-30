@Layer.core
Feature: params arrays in C# sources
  A params array is a parameter of an array type, and the arguments a call lists for it are a new array (#4113).

  @EndToEnd
  Scenario: A call lists the elements
    Given the C# method "static int Sum(int start, params int[] of) { foreach (var v in of) start += v; return start; } public static int F(int n) => Sum(1) + Sum(n, 2, 3) + Sum(0, new[] { 4, 5 });"
    When it is translated and node calls F(10)
    Then the result is 25

  Scenario: A params span is refused
    Given the file "Snippet.cs" with content "public static class Snippet { static int Count(params System.ReadOnlySpan<int> of) => of.Length; public static int F(int n) => Count(n, 2); }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "params"
