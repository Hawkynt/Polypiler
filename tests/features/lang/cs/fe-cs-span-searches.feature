@Layer.core
Feature: Searches of spans in C# sources
  IndexOf and its kin and CommonPrefixLength of a span of integers are a call of a function of the module (#3933).

  Scenario: A search is a function of the module
    Given the file "Snippet.cs" with content "using System; using System.Buffers; public static class Snippet { public static int F(byte[] d, int n) => d.AsSpan(n).CommonPrefixLength(d) + d.AsSpan().IndexOf((byte)n); }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "index_of_byte"

  Scenario: A search of floating-point numbers is refused
    Given the file "Snippet.cs" with content "using System; using System.Buffers; public static class Snippet { public static int F(float[] d) => d.AsSpan().IndexOf(1.5f); }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "MemoryExtensions.IndexOf of float"
