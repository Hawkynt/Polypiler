@Layer.core
Feature: List interfaces in C# sources
  IReadOnlyList<T>, IReadOnlyCollection<T> and IList<T> are the list they are given (#4049).

  Scenario: A read-only list is a list
    Given the file "Snippet.cs" with content "using System; using System.Collections.Generic; public static class Snippet { private static int Sum(IReadOnlyList<int> v) { var r = 0; for (var i = 0; i < v.Count; ++i) r += v[i]; return r; } public static int F(int n) { var l = new List<int> { n, 2 }; return Sum(l); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "Sum(global::System.Collections.Generic.List<int> v)"
    And the file "out/Snippet.cs" contains "Caveats of the import: cs-list-interface."

  Scenario: An array that something else holds is refused as a list
    Given the file "Snippet.cs" with content "using System; using System.Collections.Generic; public static class Snippet { private static int First(IReadOnlyList<int> v) => v[0]; public static int F(int[] a) => First(a); }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"

  @EndToEnd
  Scenario: A list is read through its interfaces
    Given the C# method "private static int Sum(System.Collections.Generic.IReadOnlyCollection<int> v) { var r = v.Count; foreach (var x in v) r = r * 10 + x; return r; } public static int F(int n) { var l = new System.Collections.Generic.List<int> { n, 4 }; System.Collections.Generic.IList<int> w = l; w.Add(5); return Sum(l.AsReadOnly()); }"
    When it is translated and node calls F(3)
    Then the result is 3345
