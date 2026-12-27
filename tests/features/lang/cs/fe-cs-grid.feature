@Layer.core
Feature: Constant tables of several dimensions in C# sources
  The C# frontend imports a static readonly table of several dimensions as one flat constant (#3083).

  Scenario: A table of two dimensions read in counted loops is a flat constant
    Given the file "Snippet.cs" with content "public static class Snippet { static readonly byte[,] T = { { 1, 2, 3 }, { 4, 5, 6 } }; public static int F() { var s = 0; for (var i = 0; i < 2; ++i) for (var j = 0; j < 3; ++j) s += T[i, j]; return s; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to rust --output out"
    Then the exit code is 0
    And the file "out/src/snippet.rs" contains "static T: [u8; 6] = [1, 2, 3, 4, 5, 6];"

  Scenario: A written array of two dimensions is refused
    Given the file "Snippet.cs" with content "public static class Snippet { static readonly byte[,] T = { { 1, 2 }, { 3, 4 } }; public static int F() { T[0, 1] = 9; return T[0, 1]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "the array T of the type byte[*,*], which is no table of constants that is only read"
