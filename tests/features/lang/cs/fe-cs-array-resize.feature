@Layer.core
Feature: Array.Resize in C# sources
  The C# frontend imports Array.Resize as a new array the kept elements are copied into, made only where the
  length changes; an array the source shows is never null needs no test for null (#3591).

  Scenario: A buffer that grows stays a vector
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(int n) { var a = new byte[] { 1, 2, 3 }; Array.Resize(ref a, n); return a[0] + a.Length; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to rust --output out"
    Then the exit code is 0
    And the file "out/src/snippet.rs" contains "Vec<u8>"

  Scenario: An array of truth values is refused
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(int n) { var a = new bool[4]; Array.Resize(ref a, n); return a.Length; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "Array.Resize of bool[]"
