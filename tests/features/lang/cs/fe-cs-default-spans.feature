@Layer.core
Feature: Optional span parameters of C# sources
  A span or a memory whose default value is default is an empty view where a call leaves it out (#3174).

  Scenario: A span that is left out is an empty one
    Given the file "Snippet.cs" with content "using System; public static class Snippet { static int G(int n, ReadOnlySpan<byte> p = default) => n + p.Length; public static int F(int n) => G(n); }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "G(n, "

  Scenario: A span of characters that is left out is refused
    Given the file "Snippet.cs" with content "using System; public static class Snippet { static int G(int n, ReadOnlySpan<char> p = default) => n; public static int F(int n) => G(n); }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "System.ReadOnlySpan<char>"

  Scenario: A span of an array that may be null is empty
    Given the file "Snippet.cs" with content "using System; public static class Snippet { static byte[] Pick(int n) => n > 0 ? new byte[n] : null; public static int F(int n) => Pick(n).AsSpan().Length; }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "== null) ? global::System.MemoryExtensions.AsSpan(new byte[] { }) : "

  Scenario: A span of an array that is there is made without a test
    Given the file "Snippet.cs" with content "using System; public static class Snippet { static byte[] Pick(int n) => new byte[n]; public static int F(int n) => Pick(n).AsSpan().Length; }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "AsSpan(Pick(n)).Length;"
