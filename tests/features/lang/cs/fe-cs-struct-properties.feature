@Layer.core
Feature: Automatic properties, default values and named arguments of structs in C# sources
  The C# frontend imports an automatic property of a struct as a field (#3218).

  Scenario: An automatic property and a default value of a struct are fields
    Given the file "Snippet.cs" with content "public readonly record struct Range(int Min, int Max, int Step = 1) { public int Min { get; init; } = Min; } public static class Snippet { public static int F() => new Range(1, Max: 9).Step; }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "Step"

  Scenario: A constructor that computes is refused by name
    Given the file "Snippet.cs" with content "public struct Twice { public int N { get; } public Twice(int n) { N = n * 2; } } public static class Snippet { public static int F() => new Twice(2).N; }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a constructor with logic beyond giving each field a parameter or a constant"
