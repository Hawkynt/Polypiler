@Layer.core
Feature: Constant tables of tuples in C# sources
  The C# frontend makes a table of tuples one constant table per element (#3115).

  Scenario: A table of tuples is imported
    Given the file "Snippet.cs" with content "public static class Snippet { private static readonly (int Offset, int Bits)[] Ranges = [(0, 4), (16, 5)]; public static int F(int n) => Ranges[n].Offset + Ranges[n].Bits; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0

  Scenario: A table of tuples that is passed is refused
    Given the file "Snippet.cs" with content "public static class Snippet { private static readonly (int, int)[] T = [(0, 4)]; private static int G((int, int)[] t) => t[0].Item2; public static int F(int n) => G(T); }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "the table T of tuples, which is not only read by element"

  Scenario: A table of tuples with a text is read by entry
    Given the file "Snippet.cs" with content "public static class Snippet { private static readonly (string, int)[] T = [(nameof(F), 1), (nameof(Snippet), 2)]; public static string F(int n) { var t = T[n]; return t.Item1 + t.Item2; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
