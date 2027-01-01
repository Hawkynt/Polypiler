@Layer.core
Feature: Encodings in C# sources
  Texts are read out of bytes and written into them by the encodings that Encoding names, with the
  replacements of .NET (#4076), and trimmed by one character (#4077).

  @EndToEnd
  Scenario: A name is read out of a header
    Given the C# method "public static int F(int n) { byte[] h = { 80, 75, 200, 0 }; var s = System.Text.Encoding.ASCII.GetString(h, 0, n); return s.Length * 1000 + s[n - 1]; }"
    When it is translated and node calls F(3)
    Then the result is 3063

  @EndToEnd
  Scenario: Ill-formed UTF-8 becomes replacement characters
    Given the C# method "public static int F(int n) { byte[] b = { 0xE2, 0x82, 0xC3, (byte)n }; var s = System.Text.Encoding.UTF8.GetString(b); return s[0] - s[1] + s.Length; }"
    When it is translated and node calls F(169)
    Then the result is 65302

  @EndToEnd
  Scenario: A padded name is cut
    Given the C# method "public static int F(int n) { var s = 'a' + new string(' ', n); return s.TrimEnd(' ').Length * 10 + s.Length; }"
    When it is translated and node calls F(3)
    Then the result is 14

  Scenario: The bytes of a constant text are a table
    Given the file "Snippet.cs" with content "public static class Snippet { private static readonly byte[] Magic = System.Text.Encoding.ASCII.GetBytes(\"RIFF\"); public static int F(int n) => Magic[n]; }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "{ 82, 73, 70, 70 }"

  Scenario: The bytes of a Latin-1 text known at run time are refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static byte[] F(string s) => System.Text.Encoding.Latin1.GetBytes(s); }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "Encoding.Latin1.GetBytes"
