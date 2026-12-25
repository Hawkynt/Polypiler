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
