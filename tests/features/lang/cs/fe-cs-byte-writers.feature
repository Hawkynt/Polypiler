@Layer.core
Feature: Bytes of numbers in C# sources
  The C# frontend imports BitConverter.GetBytes and BitConverter.TryWriteBytes as endian stores, in a private
  function of the module where an array is made or the length of the span has to be tested (#3156).

  Scenario: A number is stored where the span is long enough
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(int n) { var a = new byte[8]; BitConverter.TryWriteBytes(a.AsSpan(4, 4), n); return a[4]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "a[4] = (byte)"

  Scenario: A span of an unknown length is tested
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static bool F(int n) { var a = new byte[n]; return BitConverter.TryWriteBytes(a, n); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "TryWriteInt32"

  Scenario: The bytes of a half are refused
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(int n) => BitConverter.GetBytes((Half)n)[0]; }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "BitConverter.GetBytes"
