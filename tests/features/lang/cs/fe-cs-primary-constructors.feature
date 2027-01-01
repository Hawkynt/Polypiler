@Layer.core
Feature: Primary constructors in C# sources
  The C# frontend imports a class with a primary constructor as a class with a constructor, and keeps a
  parameter its members use in a private field; one of a struct that computes is a function (#3136, #3953).

  Scenario: A parameter a method uses is a private field
    Given the file "Snippet.cs" with content "public static class Snippet { private sealed class Counter(int start) { public int Next() => ++start; } public static int F(int i) { var c = new Counter(i); c.Next(); return c.Next(); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "private int start;"

  Scenario: A parameter only an initializer uses is no field
    Given the file "Snippet.cs" with content "public static class Snippet { private sealed class Ring(int size) { public readonly byte[] Data = new byte[size]; } public static int F(int i) { var r = new Ring(i); return r.Data.Length; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "this.Data = new byte[size];"

  Scenario: A struct with a primary constructor that computes gets a function
    Given the file "Snippet.cs" with content "public struct P(int x) { public int A = x * 2; } public static class Snippet { public static int F(int i) { var p = new P(i); return p.A; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "P_Create(int x)"
