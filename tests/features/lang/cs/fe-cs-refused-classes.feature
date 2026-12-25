@Layer.core
Feature: Objects of refused classes in C# sources
  Code that creates an object of a class the C# frontend refuses is refused with it, by name, and the
  construct that made the class refused is reported (#3139).

  Scenario: An object initializer of a refused class
    Given the file "Snippet.cs" with content "public sealed class A { protected int v; public int Z { get; set; } } public static class Snippet { public static int F(int n) { var a = new A { Z = n }; return a.Z; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a protected field"
    And stderr contains "a new object of A, which is refused"
