@Layer.core
Feature: Several C# source files are one import

  The files of a project are read as one program, in whatever order they are given (#4568).

  Scenario: A constant of the file beside it is found
    Given the C# file "A.cs" with "public static class A { public static int F() => B.N; }"
    And the C# file "B.cs" with "public static class B { public const int N = 7; }"
    When the C# files are imported together
    Then the interpreter gives 7 for "F"

  Scenario: The order of the files does not matter
    Given the C# file "B.cs" with "public static class B { public const int N = 7; }"
    And the C# file "A.cs" with "public static class A { public static int F() => B.N; }"
    When the C# files are imported together
    Then the interpreter gives 7 for "F"

  Scenario: With implicit usings a span is found
    Given the C# file "S.cs" with "public static class S { public static int F() => L(new byte[3]); private static int L(ReadOnlySpan<byte> s) => s.Length; }"
    When the C# files are imported together with implicit usings
    Then the interpreter gives 3 for "F"

  Scenario: Without implicit usings a span is not found
    Given the C# file "S.cs" with "public static class S { public static int F(ReadOnlySpan<byte> s) => s.Length; }"
    When the C# files are imported together
    Then the import is refused with "PLY1000" at "S.cs"

  Scenario: A file given twice is refused
    Given the C# file "A.cs" with "public static class A { public static int F() => 1; }"
    And the C# file "A.cs" with "public static class B { public static int F() => 2; }"
    When the C# files are imported together
    Then the import is refused with "PLY1004" at "A.cs"

  Scenario: An initializer that needs a field of another part is refused
    Given the C# file "A.cs" with "public static partial class C { private static readonly int s_a = 2; public static int F() => s_b; }"
    And the C# file "B.cs" with "public static partial class C { private static readonly int s_b = s_a + 1; }"
    When the C# files are imported together
    Then the import is refused with "PLY1002" at "B.cs"
