@Layer.core
Feature: Value tuples in C# sources
  The C# frontend makes a value tuple a struct of the module and stores a deconstruction element by element (#3105).

  Scenario: A method that returns a tuple is imported
    Given the file "Snippet.cs" with content "public static class Snippet { private static (int Length, int Distance) Find(int n) => (n + 1, n * 2); public static int F(int n) { var (length, distance) = Find(n); (length, distance) = (distance, length); return length * 10 + distance; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0

  Scenario: A nested deconstruction is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int n) { var ((a, b), c) = ((n, 2), 3); return a + b + c; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a nested deconstruction"
