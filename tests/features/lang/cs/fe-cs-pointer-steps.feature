@Layer.core
Feature: Steps of pointers as values in C# sources

  A step of a pointer whose value is used, as C code walks a buffer, is the access and the step (#3727).

  @EndToEnd
  Scenario: A copy that steps both pointers gives what .NET gives
    Given the C# method "private static unsafe void Copy(int* d, int* s, int n) { while (n-- > 0) *d++ = *s++; } public static unsafe int F(int n) { int[] a = { 1, 2, n }; int[] b = new int[3]; fixed (int* d = b, s = a) Copy(d, s, 3); return b[0] * 1000 + b[1] * 100 + b[2] * 11; }"
    When it is translated and node calls F(3)
    Then the result is 1233

  @EndToEnd
  Scenario: Two steps of one pointer in one expression are taken from left to right
    Given the C# method "public static unsafe int F(int n) { int[] a = { 1, 2, 3, 4, 5 }; fixed (int* p = a) { int* q = p + n; return *q++ * 100 + *++q * 10 + (int)(q - p); } }"
    When it is translated and node calls F(1)
    Then the result is 243

  Scenario: A step that is taken only sometimes is refused
    Given the file "C.cs" with content "public static class C { public static unsafe bool F(int[] a, bool c) { fixed (int* p = a) { int* q = p; return c && *q++ == 1; } } }"
    When I run "polypiler translate C.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "a step of a pointer whose value is used"
