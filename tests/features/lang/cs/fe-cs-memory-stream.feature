@Layer.core
Feature: Memory streams that collect output in C# sources
  The C# frontend imports a MemoryStream that a method only writes to, measures and copies out as a list
  of bytes, and refuses every other use of one (#3055).

  Scenario: An encoder that writes to a memory stream holds a list in C#
    Given the file "Snippet.cs" with content "using System.IO; public static class Snippet { public static byte[] F(byte[] a) { using var m = new MemoryStream(); m.WriteByte((byte)a.Length); m.Write(a); return m.ToArray(); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "Generic.List<byte>()"

  Scenario: A memory stream whose position is set is refused
    Given the file "Snippet.cs" with content "using System.IO; public static class Snippet { public static byte[] F(byte[] a) { using var m = new MemoryStream(); m.Write(a); m.Position = 0; m.WriteByte(1); return m.ToArray(); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "MemoryStream.Position set or stepped"
