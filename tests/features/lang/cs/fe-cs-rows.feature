@Layer.core
Feature: Arrays of arrays in C# sources
  The C# frontend imports arrays of arrays that are made with their rows, and refuses the ones whose rows
  .NET fills with null (#2939), unless every row is given before one can be read (#3122).

  Scenario: A table of rows is a list of lists in Python
    Given the file "Snippet.cs" with content "public static class Snippet { private static readonly byte[][] Boxes = [[3, 8], [1]]; public static int Pick(int i, int j) => Boxes[i][j]; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "[[3, 8], [1]]"

  Scenario: An array of arrays without its rows is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int n) { var a = new int[n][]; return a[0].Length; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "an array of arrays without its rows"

  Scenario: An array whose rows a loop makes is imported
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int n) { var a = new int[n][]; for (var i = 0; i < n; ++i) a[i] = new int[4]; a[1][2] = 7; return a[1][2] + a[0].Length; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "[None] *"

  Scenario: An array one of whose rows is read before it is made is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int n) { var a = new int[n][]; for (var i = 1; i < n; ++i) a[i] = new int[4]; return a[0].Length; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "an array of arrays without its rows"

  Scenario: Rows that are arrays of rows themselves are imported
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int n) { var a = new int[n][][]; for (var i = 0; i < n; ++i) { a[i] = new int[2][]; for (var j = 1; j >= 0; --j) a[i][j] = new int[] { i, j }; } return a[1][1][0] + a[1][0].Length; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "[None] *"

  Scenario: A row only one branch gives is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int n) { var a = new int[n][]; for (var i = 0; i < n; ++i) if (i != 2) a[i] = new int[4]; else a[0] = new int[4]; return a[0].Length; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "an array of arrays without its rows"
