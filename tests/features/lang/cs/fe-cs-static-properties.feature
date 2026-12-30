@Layer.core
Feature: Constant static properties in C# sources

  Scenario: A table written as a span property is a constant table in Python
    Given the file "Snippet.cs" with content "using System; public static class Snippet { private static ReadOnlySpan<int> Base => [3, 4, 5]; public static int F(int i) => Base[i]; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "(3, 4, 5)"

  Scenario: A computed static property is refused
    Given the file "Snippet.cs" with content "public static class Snippet { static int _n; static int Next => ++_n; public static int F() => Next; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a static property that is not a constant"

  @EndToEnd
  Scenario: A table is built from a table that is also used as a whole
    Given the C# method "private static System.ReadOnlySpan<int> Base => [3, 4, 5, 6]; private static readonly int[] Sums = Made(4); private static int[] Made(int n) { var a = new int[n]; for (var i = 0; i < n; ++i) a[i] = Base[i] + i; return a; } public static int F(int n) { var all = Base; return Sums[n] * 10 + all[n]; }"
    When it is translated and node calls F(3)
    Then the result is 96

  Scenario: A table built from a field that changes is refused
    Given the file "Snippet.cs" with content "public static class Snippet { private static int _n = 2; private static readonly int[] Sums = Made(); private static int[] Made() { ++_n; return new int[_n]; } public static int F(int n) => Sums.Length; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "which reads or writes a static field"
