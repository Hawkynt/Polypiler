@Layer.core
Feature: Arrays of arrays in C# sources
  The C# frontend imports arrays of arrays that are made with their rows, and refuses the ones whose rows
  .NET fills with null (#2939).

  Scenario: A table of rows is a list of lists in Python
    Given the file "Snippet.cs" with content "public static class Snippet { private static readonly byte[][] Boxes = [[3, 8], [1]]; public static int Pick(int i, int j) => Boxes[i][j]; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "[[3, 8], [1]]"

  Scenario: An array of arrays without its rows is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int n) { var a = new int[n][]; return a.Length; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "an array of arrays without its rows"
