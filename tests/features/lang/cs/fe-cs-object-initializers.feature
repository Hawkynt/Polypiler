@Layer.core
Feature: Object initializers inside expressions in C# sources
  An object with the entries of its initializer is made in front of the statement that uses it, where C#
  always makes it (#4079).

  @EndToEnd
  Scenario: A list takes an object with its entries
    Given the C# method "private sealed class E { public int A; public int B; } public static int F(int n) { var l = new System.Collections.Generic.List<E>(); l.Add(new E { A = n, B = 2 }); return l[0].A * 10 + l[0].B; }"
    When it is translated and node calls F(3)
    Then the result is 32

  @EndToEnd
  Scenario: Nested objects are filled from the outside in
    Given the C# method "private sealed class E { public int A; public E Next; } private static int G(E e) => e.A * 10 + e.Next.A; public static int F(int n) => G(new E { A = n, Next = new E { A = n + 1 } });"
    When it is translated and node calls F(3)
    Then the result is 34

  Scenario: An object that is not always made is refused
    Given the file "Snippet.cs" with content "public static class Snippet { private sealed class E { public int A; } private static int G(E e) => e.A; public static int F(int n) => n > 0 ? G(new E { A = n }) : 0; }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "an object initializer inside an expression"
