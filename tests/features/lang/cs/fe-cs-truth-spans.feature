@Layer.core
Feature: Spans of truth values in C# sources
  A Span<bool> that is the whole of a new array is that array (#3874).

  Scenario: Marks on the stack are an array
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(int n) { Span<bool> seen = stackalloc bool[4]; seen[n & 3] = true; return seen[2] ? 1 : 0; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "new bool[4]"

  Scenario: A part of a span of truth values is refused
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(int n) { Span<bool> seen = stackalloc bool[4]; return seen[1..].Length; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a range of a System.Span<bool>"

  @EndToEnd
  Scenario: A round writes one span and copies it back
    Given the C# method "public static int F(int n) { System.Span<bool> a = stackalloc bool[4]; System.Span<bool> b = stackalloc bool[4]; a[n] = true; for (var i = 0; i < 4; ++i) b[i] = a[i] ^ a[(i + 1) & 3]; b.CopyTo(a); var r = 0; foreach (var x in a) r = r * 10 + (x ? 1 : 0); return r; }"
    When it is translated and node calls F(3)
    Then the result is 11
