@Layer.core
Feature: Structs passed by reference in C# sources

  A struct is passed by ref, out and in as a number is. An out struct is given as a whole before a field of it
  is written (#4475).

  Scenario: A function gives a struct through an out parameter
    Given the file "Heads.cs" with content "public readonly record struct Head(int Size, int Kind); public static class Heads { private static bool TryRead(int[] d, out Head h) { if (d.Length < 2) { h = default; return false; } h = new Head(d[0], d[1]); return true; } public static int F(int n) => TryRead([n, 3], out var h) ? h.Size * h.Kind : -1; }"
    When I run "polypiler translate Heads.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Heads.cs" contains "out Head h"

  Scenario: An out parameter that is given field by field is refused by name
    Given the file "Heads.cs" with content "public struct Head { public int Size; public int Kind; } public static class Heads { private static void Read(int n, out Head h) { h.Size = n; h.Kind = 3; } public static int F(int n) { Read(n, out var h); return h.Size * h.Kind; } }"
    When I run "polypiler translate Heads.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "the out parameter h of a struct, which is given field by field"
