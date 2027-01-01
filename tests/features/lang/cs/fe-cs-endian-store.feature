@Layer.core
Feature: Endian stores of any value in C# sources
  The C# frontend imports the writes of BinaryPrimitives in the order .NET checks the span and evaluates the value (#3075).

  Scenario: A word read from an array is stored behind the check of the span
    Given the file "Snippet.cs" with content "using System; using System.Buffers.Binary; public static class Snippet { public static void F(byte[] a, uint[] s, int i) { BinaryPrimitives.WriteUInt32BigEndian(a.AsSpan(i * 4, 4), s[i]); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "throw new global::System.ArgumentOutOfRangeException()"

  Scenario: A store to a public table of the module writes the one array its function gives
    Given the file "Snippet.cs" with content "using System; using System.Buffers.Binary; public static class Snippet { public static readonly byte[] T = { 1, 2, 3, 4 }; public static void F(uint[] s) { BinaryPrimitives.WriteUInt32BigEndian(T, s[0]); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "def t("
