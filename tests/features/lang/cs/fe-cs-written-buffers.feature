@Layer.core
Feature: Buffers and tables written with their values in C# sources
  The C# frontend imports stackalloc with an initializer (#3895), static properties of classes that are
  constants (#3896) and the bits of numbers as unsigned integers (#3897), and names a field no record
  of the IR can have (#3898).

  @EndToEnd
  Scenario: A stackalloc with values gives what .NET gives
    Given the C# method "public static int F(int v) { System.Span<int> s = stackalloc int[] { v, 2, 3 }; s[1] += s[0]; return s[1] * s.Length; }"
    When it is translated and node calls F(5)
    Then the result is 21

  @EndToEnd
  Scenario: The bits of a number as an unsigned integer
    Given the C# method "public static uint F(int x) => System.BitConverter.SingleToUInt32Bits(x);"
    When it is translated and node calls F(-2)
    Then the result is 3221225472

  Scenario: A stackalloc with values into a pointer is refused
    Given the file "P.cs" with content "public static class P { public static unsafe int F() { int* p = stackalloc int[] { 1, 2 }; return *p; } }"
    When I run "polypiler translate P.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "stackalloc with an initializer"

  Scenario: The bits of a Half are refused
    Given the file "H.cs" with content "public static class H { public static float F(ushort x) => (float)System.BitConverter.UInt16BitsToHalf(x); }"
    When I run "polypiler translate H.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "System.Half"

  Scenario: A table in a static property of a class is a constant of the module
    Given the file "Coder.cs" with content "using System; public sealed class Coder { public static ReadOnlySpan<int> Steps => [5, 6, 7]; public int At(int i) => Steps[i]; }"
    When I run "polypiler translate Coder.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/CoderModule.cs" contains "Coder_Steps"

  Scenario: A static property that holds an object is a static field of the class
    Given the file "Coder.cs" with content "public sealed class Coder { public int N = 3; public static Coder Instance { get; } = new(); }"
    When I run "polypiler translate Coder.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/CoderModule.cs" contains "public static Coder Instance = "

  Scenario: A record with rows is refused at the field
    Given the file "R.cs" with content "public sealed record R { public byte[][] M { get; init; } = []; }"
    When I run "polypiler translate R.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a field of the type u8[][] in a record, which compares it"

  Scenario: A class with rows is imported
    Given the file "R.cs" with content "public sealed class R { public byte[][] M { get; init; } = []; }"
    When I run "polypiler translate R.cs --from csharp --to python --output out"
    Then the exit code is 0
