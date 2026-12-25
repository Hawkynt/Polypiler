@Layer.core
Feature: Texts read as integers of a base in C# sources
  The C# frontend imports Convert.ToInt32(text, 2), Convert.ToUInt64(text, 16) and their like as a private
  function of the module, one per type and base, with the exceptions of .NET (#3173).

  Scenario: Hexadecimal digits are read by a function of the module
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static ulong F(string s) => Convert.ToUInt64(s, 16); }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "ParseUInt64Hexadecimal"

  Scenario: A base that is no constant is refused
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(string s, int b) => Convert.ToInt32(s, b); }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "Convert.ToInt32(String, Int32) with a base other than the constant 2, 8 or 16"
