@Layer.core
Feature: Constant tables handed on in C# sources
  The C# frontend imports a static readonly table that is passed, copied or viewed (#3080).

  Scenario: A table read through a span stays a constant
    Given the file "Snippet.cs" with content "using System; public static class Snippet { static readonly uint[] Iv = [1, 2, 3]; static uint First(ReadOnlySpan<uint> v) => v[0]; public static uint F() => First(Iv); }"
    When I run "polypiler translate Snippet.cs --from csharp --to rust --output out"
    Then the exit code is 0
    And the file "out/src/snippet.rs" contains "static IV: [u32; 3] = [1, 2, 3];"

  Scenario: A public table used as an array is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static readonly uint[] Iv = [1, 2, 3]; static uint First(uint[] v) => v[0]; public static uint F() => First(Iv); }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "the static readonly array 'Iv' used as a value"
