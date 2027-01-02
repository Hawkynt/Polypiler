@Layer.core
Feature: Copies of records with other values in C# sources
  A with expression makes a new value of a record and leaves the old one as it is (#4525).

  @EndToEnd
  Scenario: A copy of a record differs in one field
    Given the C# method "public readonly record struct P(int X, int Y); public static int F(int n) { var p = new P(n, 2); var q = p with { X = p.X + 1 }; return q.X * 100 + q.Y * 10 + p.X; }"
    When it is translated and node calls F(3)
    Then the result is 423

  Scenario: A copy of a record in a hierarchy is refused
    Given the file "Other.cs" with content "public static class Other { public record A(int X); public record B(int X, int Y) : A(X); public static int F(int n) { var b = new B(n, 2); return (b with { Y = 3 }).Y; } }"
    When I run "polypiler translate Other.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a record in a hierarchy"
