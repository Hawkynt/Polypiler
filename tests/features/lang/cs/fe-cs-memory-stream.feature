@Layer.core
Feature: Memory streams that collect output in C# sources
  The C# frontend imports a MemoryStream that is only written to, measured and copied out as a list of
  bytes (#3055), wherever it is held (#3948), and refuses every other use of one.

  @EndToEnd
  Scenario: A memory stream kept in a field and handed to a helper
    Given the file "Snippet.cs" with content "using System.IO; public static class Snippet { public static int F(int n) { var w = new Writer(); w.Two(n); var s = 0; foreach (var b in w.Finish()) s += b; return s; } } public sealed class Writer { private readonly MemoryStream _out = new(); public void Two(int v) { Put(this._out, v); Put(this._out, v + 1); } private static void Put(MemoryStream m, int v) { m.WriteByte((byte)v); } public byte[] Finish() => this._out.ToArray(); }"
    When it is translated and node calls F(3)
    Then the result is 7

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
