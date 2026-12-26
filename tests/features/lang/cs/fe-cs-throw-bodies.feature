@Layer.core
Feature: Bodies that only throw in C# sources
  The C# frontend imports "=> throw e" as the body of what returns nothing (#3157).

  Scenario: A helper that only throws
    Given the file "Snippet.cs" with content "using System; public static class Snippet { static void Bad() => throw new InvalidOperationException(); public static int F(int n) { if (n < 0) Bad(); return n; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "throw new global::System.InvalidOperationException"

  Scenario: A helper that throws a refused class
    Given the file "Snippet.cs" with content "using System; public static class Snippet { static void Bad() => throw new TimeZoneNotFoundException(); public static int F(int n) { if (n < 0) Bad(); return n; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "TimeZoneNotFoundException"
