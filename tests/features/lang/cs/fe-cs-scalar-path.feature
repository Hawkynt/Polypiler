@Layer.core
Feature: The plain path beside vector code in C# sources
  The C# frontend imports the code .NET runs on a machine without vector instructions (#3091).

  Scenario: The loop beside a vector path is imported alone
    Given the file "Snippet.cs" with content "using System.Runtime.Intrinsics; public static class Snippet { public static int F(byte[] d) { var i = 0; if (Vector256.IsHardwareAccelerated) while (i + 32 <= d.Length && Vector256.Create(d, i) == Vector256<byte>.Zero) i += 32; while (i < d.Length && d[i] == 0) ++i; return i; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0

  Scenario: Vector code behind no question is refused
    Given the file "Snippet.cs" with content "using System.Runtime.Intrinsics; public static class Snippet { public static int F(byte[] d) => Vector256.Create(d, 0) == Vector256<byte>.Zero ? 1 : 0; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
