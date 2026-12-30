@Layer.core
Feature: Ranges with a computed start in C# sources
  The start of a range is evaluated once, whatever expression it is (#4526).

  @EndToEnd
  Scenario: The start of a range is computed
    Given the C# method "public static int F(int n) { System.ReadOnlySpan<byte> s = new byte[] { 1, 2, 3, 4, 5, 6 }; long from = n; var part = s[(int)from..(int)(from + 2)]; return part.Length * 100 + part[0]; }"
    When it is translated and node calls F(3)
    Then the result is 204

  Scenario: An end counted from the end of a call is refused
    Given the file "Other.cs" with content "using System; public static class Other { static ReadOnlySpan<byte> V(byte[] a) => a; public static int F(int n) { var a = new byte[n]; return V(a)[^2..].Length; } }"
    When I run "polypiler translate Other.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "an index from the end of a view that is not a variable"
