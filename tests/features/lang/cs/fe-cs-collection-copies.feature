@Layer.core
Feature: Lists and sets made of other collections in C# sources
  The C# frontend imports a list or a set created from another collection as a copy of its elements,
  and refuses a set created from a set (#3290).

  Scenario: A list made of a list is a copy in C#
    Given the file "Snippet.cs" with content "using System.Collections.Generic; public static class Snippet { public static byte[] F(byte[] a) { var l = new List<byte>(); l.AddRange(a); var m = new List<byte>(l) { 7 }; return m.ToArray(); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "List<byte>(l.ToArray())"

  Scenario: A set made of a set is refused
    Given the file "Snippet.cs" with content "using System.Collections.Generic; public static class Snippet { public static int F(int n) { var s = new HashSet<int> { n }; var t = new HashSet<int>(s); return t.Count; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "new HashSet<int>(System.Collections.Generic.HashSet<int>)"
