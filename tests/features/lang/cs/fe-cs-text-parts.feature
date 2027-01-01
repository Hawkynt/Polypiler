@Layer.core
Feature: Parts of a text in C# sources
  A range of a string is the substring the compiler makes of it, and a test for null or the empty text
  asks for the empty text (#4112).

  @EndToEnd
  Scenario: The ends of a name are cut
    Given the C# method "public static int F(int n) { var s = new string('x', 5); return s[1..^1].Length * 10 + s[n..].Length + (string.IsNullOrEmpty(s[5..]) ? 100 : 0); }"
    When it is translated and node calls F(2)
    Then the result is 133

  Scenario: The caveat of a test for null
    Given the file "Snippet.cs" with content "public static class Snippet { public static bool F(string s) => string.IsNullOrEmpty(s); }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "Caveats of the import: cs-null-text."

  Scenario: An end with an effect is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static string F(string s, int n) => s[n..++n]; }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "an end of a range of a string that has an effect"

  @EndToEnd
  Scenario: A part outside of a text is caught as in .NET
    Given the C# method "public static int F(int n) { var s = new string('x', 4); try { return s.Substring(n).Length; } catch (System.ArgumentOutOfRangeException) { return -7; } }"
    When it is translated and node calls F(5)
    Then the result is -7
