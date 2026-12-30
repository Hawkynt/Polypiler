@Layer.core
Feature: Sorts in C# sources
  The C# frontend imports Array.Sort and List<T>.Sort with the order .NET gives, elements that compare as equal included (#3937).

  @EndToEnd
  Scenario: Ties end where .NET leaves them
    Given the C# method "public static int F(int n) { var a = new int[40]; for (var i = 0; i < 40; ++i) a[i] = i; System.Array.Sort(a, (x, y) => (x % n).CompareTo(y % n)); return a[0] * 10000 + a[1] * 100 + a[2]; }"
    When it is translated and node calls F(3)
    Then the result is 3633

  @EndToEnd
  Scenario: A list of integers is sorted
    Given the C# method "public static int F(int n) { var l = new System.Collections.Generic.List<int> { 3, n, 2 }; l.Sort(); return l[0] * 100 + l[1] * 10 + l[2]; }"
    When it is translated and node calls F(1)
    Then the result is 123

  Scenario: The caveat states what a comparison that fails does
    Given the file "S.cs" with content "public static class S { public static void F(int[] a) => System.Array.Sort(a, (x, y) => y.CompareTo(x)); }"
    When I run "polypiler translate S.cs --from csharp --to javascript --output out"
    Then the exit code is 0
    And the file "out/S.mjs" contains "cs-sort"

  Scenario: The default order of floating-point numbers is refused
    Given the file "S.cs" with content "public static class S { public static void F(double[] a) => System.Array.Sort(a); }"
    When I run "polypiler translate S.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "Array.Sort of double"
