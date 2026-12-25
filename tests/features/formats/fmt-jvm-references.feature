@EndToEnd @Layer.jvm
Feature: Parameters passed by reference on the JVM

  An array element, a variable or a value passed by reference is an array and an index, every other
  place the accessor box (#3104, ADR 0013). The outcomes are those of the C# compiler's build.

  Scenario: The fixture of the storage references runs as the C# compiler built it
    Given the fixture of the storage references for the JVM
    When java runs its translation
    Then every method of it has the outcome of the compiled fixture

  Scenario: Two words mixed by reference are two arrays with an index each
    Given the C# with references "public static ulong f(int n) { var w = new ulong[] { (ulong)n, 3 }; for (var i = 0; i < 4; ++i) Mix(ref w[0], ref w[1], 5 + i); return w[0] ^ w[1]; } static void Mix(ref ulong a, ref ulong b, int r) { a += b; b = (b << r | b >> 64 - r) ^ a; }"
    When java runs f of 1
    Then it prints "212717568", as in .NET
    And javap shows the method "static void Mix(long[], int, long[], int, int);"
    And the translation makes no closure

  Scenario: An element outside the array throws where its reference is bound
    Given the C# with references "public static int f(int n) { var w = new ulong[2]; Skip(ref w[n]); return 7; } static void Skip(ref ulong a) { }"
    When java runs f of 2
    Then it prints "java.lang.ArrayIndexOutOfBoundsException", as in .NET
