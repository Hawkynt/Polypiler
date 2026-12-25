@Layer.core
Feature: Generic math of integers in C# sources
  The C# frontend imports the operators, constants and static methods that a constraint such as
  IBinaryInteger<T> brings, for the integer types T is used with (#3179).

  Scenario: A table generator for every width is written for the width it is used with
    Given the file "Snippet.cs" with content "using System.Numerics; public static class Snippet { public static uint F(uint p) => Next(p); private static T Next<T>(T c) where T : IBinaryInteger<T> => (c & T.One) != T.Zero ? c >>> 1 : c; }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "Next_UInt32"

  Scenario: Generic math on a floating-point type is refused
    Given the file "Snippet.cs" with content "using System.Numerics; public static class Snippet { public static double F(double a) => Twice(a); private static T Twice<T>(T a) where T : INumber<T> => a + a; }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "generic math on double"
