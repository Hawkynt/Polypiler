@Layer.core
Feature: Methods, computed properties and constants of structs in C# sources
  The C# frontend imports the members of a struct that do not write it (#3217).

  Scenario: A method and a computed property of a struct are functions of the module
    Given the file "Snippet.cs" with content "public readonly record struct Rect(int X, int Width) { public int Right => this.X + this.Width; public bool Has(int x) => x >= X && x < Right; } public static class Snippet { public static bool F(int x) => new Rect(2, 3).Has(x); }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "Rect_Has"

  Scenario: A method that writes its struct is refused by name
    Given the file "Snippet.cs" with content "public struct Counter { public int N; public void Step() { N++; } } public static class Snippet { public static int F() { var c = new Counter(); c.Step(); return c.N; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "the method Step of a struct, which writes the struct"
