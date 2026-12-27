@Layer.core
Feature: Local functions that take spans and references in C# sources
  The C# frontend makes a local function whose signature no function type has a function of the module (#3101).

  Scenario: Local functions with a span and a ref parameter are imported
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(byte[] d) { var p = 0; var s = 0; while (p < d.Length) s = s * 3 + Read(d, ref p); return s; static int Read(ReadOnlySpan<byte> x, ref int at) => x[at++]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0

  Scenario: One that uses a variable of the function around it is refused
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(byte[] d, int k) { return Read(d); int Read(ReadOnlySpan<byte> x) => x[k]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a local function with a span or a ref parameter that uses 'k' of the function around it"
