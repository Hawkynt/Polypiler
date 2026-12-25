@Layer.core
Feature: Block operations on parts of arrays in C# sources
  The C# frontend imports Array.Copy from the start, Array.Clear and Array.Fill of a part and Buffer.BlockCopy
  of bytes as the block operations of the IR; a block copy of wider elements is refused (#3144).

  Scenario: A part of an array is cleared
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(int i) { var a = new int[] { 1, 2, 3, 4 }; Array.Clear(a, 1, 2); return a[i]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "AsSpan(a, 1, 2)"

  Scenario: A block copy of bytes is a copy of elements
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(int i) { var a = new byte[] { 1, 2, 3, 4 }; var b = new byte[4]; Buffer.BlockCopy(a, 0, b, 1, 3); return b[i]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "Copy("

  Scenario: A block copy of elements wider than a byte is refused
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(int i) { var a = new int[4]; var b = new int[4]; Buffer.BlockCopy(a, 0, b, 0, 8); return b[i]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "Buffer.BlockCopy from i32[] to i32[]"
