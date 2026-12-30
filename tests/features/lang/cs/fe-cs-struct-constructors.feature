@Layer.core
Feature: Constructors of structs that compute in C# sources
  The C# frontend imports a constructor of a struct that does more than assign its parameters as a function that makes the struct (#3953).

  @EndToEnd
  Scenario: Fields are computed from each other
    Given the C# method "private struct R { public int Low; public int High; public R(int a, int b) { Low = System.Math.Min(a, b); High = Low + 7; if (a > b) High += a; } } public static int F(int n) { var r = new R(n, 3); return r.Low * 100 + r.High; }"
    When it is translated and node calls F(5)
    Then the result is 315

  @EndToEnd
  Scenario: Initializers run before the body
    Given the C# method "private struct R { public int A = 4; public int B; public R(int n) { B = A * n; A = B + 1; } } public static int F(int n) { var r = new R(n); return r.A * 100 + r.B; }"
    When it is translated and node calls F(2)
    Then the result is 908

  Scenario: A struct assigned as a whole is refused
    Given the file "S.cs" with content "public struct R { public int A; public R(int a) { this = default; A = a; } } public static class S { public static int F(int n) => n; }"
    When I run "polypiler translate S.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "this assigned as a whole"
