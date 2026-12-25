@Layer.core
Feature: List.AddRange in C# sources
  The C# frontend imports AddRange of a list as the appending of each element of an array, a span or a
  list, and refuses any other sequence (#3051).

  Scenario: The elements of an array are appended to a list in C#
    Given the file "Snippet.cs" with content "using System.Collections.Generic; public static class Snippet { public static byte[] F(byte[] a, byte[] b) { var l = new List<byte>(); l.AddRange(a); l.AddRange(b); return l.ToArray(); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains ".Add(b["

  Scenario: Appending a string to a list of characters is refused
    Given the file "Snippet.cs" with content "using System.Collections.Generic; public static class Snippet { public static int F(string s) { var l = new List<char>(); l.AddRange(s); return l.Count; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "List<char>.AddRange of string"
