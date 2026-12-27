@Layer.core
Feature: The start and the end of spans in C# sources
  StartsWith and EndsWith of spans are a test of the length and a comparison of that part (#3454).

  Scenario: A signature is a test of the length and a comparison
    Given the file "Magic.cs" with content "using System; public static class Magic { static readonly byte[] Sig = { 0xFD, 0x37 }; public static bool Has(ReadOnlySpan<byte> data) => data.StartsWith(Sig); }"
    When I run "polypiler translate Magic.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Magic.cs" contains "(data.Length >= 2) && global::System.MemoryExtensions.SequenceEqual(data.Slice(0, 2), global::System.MemoryExtensions.AsSpan(Sig))"

  Scenario: The overload of one value is refused
    Given the file "Magic.cs" with content "using System; public static class Magic { public static bool Has(ReadOnlySpan<byte> data) => data.StartsWith((byte)7); }"
    When I run "polypiler translate Magic.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "MemoryExtensions.StartsWith"
