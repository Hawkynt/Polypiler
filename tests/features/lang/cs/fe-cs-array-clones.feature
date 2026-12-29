@Layer.core
Feature: Cloned arrays and scoped parameters in C# sources
  The C# frontend imports the copy (T[])array.Clone() makes (#3916) and parameters that are scoped (#3915).

  @EndToEnd
  Scenario: The copy is another array
    Given the C# method "public static int F(int n) { int[] a = [n, 2]; var b = (int[])a.Clone(); b[0] = 9; return a[0] * 10 + b[0]; }"
    When it is translated and node calls F(5)
    Then the result is 59

  Scenario: A clone that stays an object is refused
    Given the file "C.cs" with content "public static class C { public static int F(int[] a) { object b = a.Clone(); return a.Length; } }"
    When I run "polypiler translate C.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "object"

  Scenario: A scoped span is a span
    Given the file "S.cs" with content "using System; public static class S { public static int First(scoped ReadOnlySpan<int> a) => a[0]; }"
    When I run "polypiler translate S.cs --from csharp --to javascript --output out"
    Then the exit code is 0

  Scenario: Another modifier stays refused
    Given the file "S.cs" with content "using System; public static class S { public static int Sum(params ReadOnlySpan<int> a) => a.Length; }"
    When I run "polypiler translate S.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "params"
