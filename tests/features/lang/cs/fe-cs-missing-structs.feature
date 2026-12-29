@Layer.core
Feature: Structs that may be missing in C# sources
  A new struct is converted to the nullable type of the place it is given to, and a record, which compares its
  fields, has no field of such a type (#4231).

  @EndToEnd
  Scenario: The value of a struct that was missing first
    Given the C# method "private struct P { public int X; public int Y; } public static int F(int n) { P? p = null; var before = p.HasValue ? 100 : 0; p = new P { X = n, Y = 2 }; return before + p.Value.X * p.Value.Y; }"
    When it is translated and node calls F(5)
    Then the result is 10

  Scenario: A new struct is given to a variable of its nullable type
    Given the file "Pair.cs" with content "public static class Pair { struct P { public int X; public int Y; } public static int F(int n) { P? p = new P { X = n, Y = 2 }; return p.Value.X * p.Value.Y; } }"
    When I run "polypiler translate Pair.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Pair.cs" contains "P? p = new P"

  Scenario: A record with a struct that may be missing is refused
    Given the file "Item.cs" with content "public record struct R(int A); public sealed record Item(int Id, R? At); public static class S { public static int F(int n) => n; }"
    When I run "polypiler translate Item.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "a field of the type R? in a record, which compares it"
