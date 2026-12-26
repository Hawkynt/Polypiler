@Layer.core
Feature: The types of the fields of a struct in C# sources

  A field of a type no struct of the IR can hold is refused by name, at the field (#3669).

  Scenario: A string in a struct is refused where it stands
    Given the file "Tag.cs" with content "public readonly struct Tag { public readonly string Name; public Tag(string n) { this.Name = n; } } public static class Tags { public static int F(int k) => k; }"
    When I run "polypiler translate Tag.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "Tag.cs(1,46): error PLY1002: 'a field of the type string of a struct' is not supported yet"

  Scenario: A number that may be absent is held
    Given the file "Tag.cs" with content "public readonly record struct Tag(int? Size, int Kind); public static class Tags { public static int F(int k) => new Tag(k, 2).Kind; }"
    When I run "polypiler translate Tag.cs --from csharp --to csharp --output out"
    Then the exit code is 0
