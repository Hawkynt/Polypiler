@Layer.core
Feature: Constant tables handed on in C# sources
  The C# frontend imports a static readonly table that is passed, copied or viewed (#3080).

  Scenario: A table read through a span stays a constant
    Given the file "Snippet.cs" with content "using System; public static class Snippet { static readonly uint[] Iv = [1, 2, 3]; static uint First(ReadOnlySpan<uint> v) => v[0]; public static uint F() => First(Iv); }"
    When I run "polypiler translate Snippet.cs --from csharp --to rust --output out"
    Then the exit code is 0
    And the file "out/src/snippet.rs" contains "static IV: [u32; 3] = [1, 2, 3];"

  @EndToEnd
  Scenario: A public table that is computed is a function of the module
    Given the C# method "public static readonly int[] Squares = Build(); private static int[] Build() { var a = new int[5]; for (var i = 0; i < 5; ++i) a[i] = i * i; return a; } public static int F(int n) => Squares[n];"
    When it is translated and node calls F(3)
    Then the result is 9

  Scenario: A public array that may be replaced is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int[] T = [1]; public static int F() => T[0]; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a public mutable static field T"
