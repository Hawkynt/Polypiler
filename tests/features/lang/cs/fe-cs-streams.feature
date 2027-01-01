@Layer.core
Feature: Streams in C# sources
  The C# frontend imports Stream and MemoryStream as classes in memory the module declares (#3950), with
  the members the source uses, and refuses what they do not have.

  @EndToEnd
  Scenario: A decoder reads a stream another function wrote
    Given the C# method "public static int F(int n) { using var m = new System.IO.MemoryStream(); m.WriteByte((byte)n); m.WriteByte((byte)(n + 1)); m.Position = 0; return Sum(m); } static int Sum(System.IO.Stream s) { var t = 0; for (int b; (b = s.ReadByte()) >= 0; ) t += b; return t; }"
    When it is translated and node calls F(3)
    Then the result is 7

  Scenario: The module has the members its source uses
    Given the file "Reader.cs" with content "using System.IO; public sealed class Reader(Stream input) { private readonly Stream _input = input; public int Next() => this._input.ReadByte(); }"
    When I run "polypiler translate Reader.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/ReaderModule.cs" contains "class MemoryStream : Stream"
    And the file "out/ReaderModule.cs" contains "cs-memory-stream"

  Scenario: A class derived from Stream is refused
    Given the file "Reader.cs" with content "using System.IO; public sealed class Reader { public int First(Stream s) => s.ReadByte(); } public abstract class Counting : Stream { }"
    When I run "polypiler translate Reader.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "System.IO.Stream"

  Scenario: A binary reader over a stream is refused
    Given the file "Reader.cs" with content "using System.IO; public sealed class Reader { public int First(Stream s) => new BinaryReader(s).ReadByte(); }"
    When I run "polypiler translate Reader.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "System.IO.Stream"
