@Layer.core
Feature: Steps of ref parameters inside expressions in C# sources
  The C# frontend takes a step of a parameter passed by reference in front of the statement that uses its
  value, and refuses one that C# takes only sometimes or behind something it could change (#3041).

  Scenario: A cursor passed by reference is stepped in front of the statement in C#
    Given the file "Snippet.cs" with content "public static class Snippet { static int Next(byte[] d, ref int p) { return d[p++]; } public static int F(byte[] d) { int p = 0; int a = Next(d, ref p); return a * 256 + Next(d, ref p) + p; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "ref int p"

  Scenario: A step that is taken only sometimes is refused
    Given the file "Snippet.cs" with content "public static class Snippet { static int Next(byte[] d, ref int p) => p < d.Length ? d[p++] : -1; public static int F(byte[] d) { int p = 0; return Next(d, ref p); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a step of a parameter passed by reference whose value is used"
