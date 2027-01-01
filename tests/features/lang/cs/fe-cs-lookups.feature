@Layer.core
Feature: Lookups in dictionaries in C# sources
  TryGetValue wherever C# takes an expression and as a statement (#4533), GetValueOrDefault with and without a
  default value (#4534), each as one lookup.

  @EndToEnd
  Scenario: A lookup inside a condition gives its value a name
    Given the C# method "public static int F(int n) { var d = new System.Collections.Generic.Dictionary<int, int>(); d[3] = 7; d[4] = 0; var r = 0; for (var i = 0; i < n; ++i) r = r * 2 + (i > 1 && d.TryGetValue(i, out var v) ? v : 1); return r; }"
    When it is translated and node calls F(5)
    Then the result is 42

  Scenario: The text of a missing key is refused where it is read
    Given the file "Text.cs" with content "using System.Collections.Generic; public static class Text { public static int F(int n) { var d = new Dictionary<int, string>(); return d.TryGetValue(n, out var s) ? s.Length : s == null ? 1 : 2; } }"
    When I run "polypiler translate Text.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"

  @EndToEnd
  Scenario: A frequency table counts from the default value
    Given the file "Snippet.cs" with content "using System.Collections.Generic; public static class Snippet { public static int F(int n) { var d = new Dictionary<int, int>(); for (var i = 0; i < n; ++i) d[i & 3] = d.GetValueOrDefault(i & 3) + 1; return d[0] * 10 + d[2]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out"
    Then the exit code is 0
    And the file "out/Snippet.mjs" contains "(d.get(i & 3) ?? 0) + 1"

  Scenario: The text of a missing key is refused
    Given the file "Text.cs" with content "using System.Collections.Generic; public static class Text { public static bool F(int n) { var d = new Dictionary<int, string>(); return d.GetValueOrDefault(n) == null; } }"
    When I run "polypiler translate Text.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "GetValueOrDefault of a string"
