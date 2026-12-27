@Layer.core
Feature: Refused structs of C# sources
  A struct the C# frontend refuses is named where it is declared, and its creation reports nothing of its
  own (#2983).

  Scenario: The creation of a refused struct leaves the refusal of the struct
    Given the file "Snippet.cs" with content "public partial struct R { public int A; public R(int a) { A = a; } } public static class Snippet { public static int F(int x) => new R(x).A; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002: 'a partial struct' is not supported yet"

  Scenario: A supported struct is still created
    Given the file "Snippet.cs" with content "public struct R { public int A; public R(int a) { A = a; } } public static class Snippet { public static int F(int x) => new R(x).A; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
