@Layer.core
Feature: Indexers in C# sources
  The C# frontend imports the indexers of classes and structs as methods and functions (#3955).

  @EndToEnd
  Scenario: An indexer of a class is read, written and stepped
    Given the C# method "private sealed class P { private readonly int[] _t = new int[6]; public int this[int x, int y] { get => _t[y * 3 + x]; set => _t[y * 3 + x] = value; } } public static int F(int n) { var p = new P(); p[1, 1] = n; p[1, 1] += 4; p[2, 0]++; return p[1, 1] * 10 + p[2, 0]; }"
    When it is translated and node calls F(3)
    Then the result is 71

  @EndToEnd
  Scenario: An indexer of a struct
    Given the C# method "private struct P { public int A; public readonly int this[int i] => A * i; } public static int F(int n) { var p = new P { A = n }; return p[4]; }"
    When it is translated and node calls F(3)
    Then the result is 12

  Scenario: An indexer that writes the struct is refused
    Given the file "S.cs" with content "public struct P { public int A; public int this[int i] { get => A; set => A = value; } } public static class S { public static int F(int n) => n; }"
    When I run "polypiler translate S.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "the indexer of a struct, which writes the struct"
