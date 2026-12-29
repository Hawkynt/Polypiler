@Layer.core
Feature: Arrays of several dimensions in C# sources
  The C# frontend imports a static readonly table of several dimensions as one flat constant (#3083)
  and any other array of constant sizes as one flat array (#3730).

  Scenario: A table of two dimensions read in counted loops is a flat constant
    Given the file "Snippet.cs" with content "public static class Snippet { static readonly byte[,] T = { { 1, 2, 3 }, { 4, 5, 6 } }; public static int F() { var s = 0; for (var i = 0; i < 2; ++i) for (var j = 0; j < 3; ++j) s += T[i, j]; return s; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to rust --output out"
    Then the exit code is 0
    And the file "out/src/snippet.rs" contains "static T: [u8; 6] = [1, 2, 3, 4, 5, 6];"

  Scenario: A written array of two dimensions is one flat array
    Given the file "Snippet.cs" with content "internal sealed class C { private readonly int[,] _t = new int[2, 3]; public void Set(int i, int j, int v) => this._t[i, j] = v; public int Get(int i, int j) => this._t[i, j]; } public static class Snippet { public static int F(int j) { var c = new C(); c.Set(1, j, 7); return c.Get(1, 2); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "[0] * 6"

  Scenario: An array whose sizes are no constants is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int n) { var t = new int[n, 2]; t[0, 1] = 9; return t[0, 1]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "the array t of the type int[*,*], which is not made with constant sizes"
