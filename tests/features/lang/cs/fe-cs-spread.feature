@Layer.core
Feature: Collection expressions that are one spread in C# sources
  The C# frontend imports [.. source] as the copy it is, and refuses a spread beside other elements (#3064).

  Scenario: A list spread into an array is copied once
    Given the file "Snippet.cs" with content "using System.Collections.Generic; public static class Snippet { public static byte[] F(byte[] a) { var l = new List<byte>(); foreach (var x in a) l.Add((byte)(x ^ 1)); return [.. l]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains ".ToArray()"

  Scenario: A spread beside other elements is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int[] F(int[] a) { return [.. a, 1]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a spread beside other elements"
