@Layer.core
Feature: Operators of structs in C# sources
  The C# frontend imports the operators and the conversions a struct declares as functions (#3954).

  @EndToEnd
  Scenario: An operator and a compound assignment
    Given the C# method "private struct P { public int X; public static P operator -(P a, P b) => new P { X = a.X - b.X }; public static P operator *(P a, int k) => new P { X = a.X * k }; } public static int F(int n) { var p = new P { X = n }; p -= new P { X = 1 }; return (p * 10).X; }"
    When it is translated and node calls F(5)
    Then the result is 40

  @EndToEnd
  Scenario: A conversion the compiler inserts
    Given the C# method "private struct P { public int X; public static implicit operator P(int x) => new P { X = x + 1 }; public static explicit operator int(P p) => p.X * 2; } public static int F(int n) { P p = n; return (int)p; }"
    When it is translated and node calls F(5)
    Then the result is 12

  Scenario: An operator that steps is refused
    Given the file "S.cs" with content "public struct P { public int X; public static P operator ++(P a) => a; } public static class S { public static int F(int n) => n; }"
    When I run "polypiler translate S.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "the operator ++ of a struct"
