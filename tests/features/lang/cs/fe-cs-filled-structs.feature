@Layer.core
Feature: Structs filled field by field in C# sources

  A struct declared without a value has its default value before its first field is written (#3668).

  Scenario: A struct filled field by field has a value first
    Given the file "Pair.cs" with content "public static class Pair { struct P { public int X; public int Y; } public static int F(int n) { P p; p.X = n; p.Y = 3; return p.X + p.Y; } }"
    When I run "polypiler translate Pair.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Pair.cs" contains "P p = default;"

  Scenario: One with an array is refused
    Given the file "Pair.cs" with content "public static class Pair { struct P { public int[] A; public int Y; } public static int F(int n) { P p; p.Y = n; return p.Y; } }"
    When I run "polypiler translate Pair.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "which has a field of an array type"
