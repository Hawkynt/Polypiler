@Layer.core
Feature: List.Remove in C# sources
  The C# frontend imports List<T>.Remove as the search of IndexOf and the removal of the element it finds (#4900).

  @EndToEnd
  Scenario: The first equal element is removed
    Given the C# method "public static int F(int n) { var l = new System.Collections.Generic.List<int> { 5, 6, 5 }; var was = l.Remove(n); return (was ? 100 : 0) + l.Count * 10 + l[0]; }"
    When it is translated and node calls F(5)
    Then the result is 126

  @EndToEnd
  Scenario: A list without the element stays as it is
    Given the C# method "public static int F(int n) { var l = new System.Collections.Generic.List<int> { 5, 6, 5 }; l.Remove(n); return l.Count * 10 + l[0]; }"
    When it is translated and node calls F(7)
    Then the result is 35

  Scenario: RemoveAll is refused
    Given the file "S.cs" with content "public static class S { public static void F(System.Collections.Generic.List<int> l) => l.RemoveAll(x => x > 1); }"
    When I run "polypiler translate S.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "List<int>.RemoveAll"
