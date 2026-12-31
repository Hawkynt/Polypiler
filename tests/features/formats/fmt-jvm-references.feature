@EndToEnd @Layer.jvm
Feature: Parameters passed by reference on the JVM

  An array element, a variable or a value passed by reference is an array and an index, for numbers, truth
  values, arrays and objects (#4277), a span an object that holds it (#4476), every other place the accessor box (#3104, ADR 0013). The outcomes are those of the C# compiler's build.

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

  Scenario: Two arrays swapped by reference are two arrays of arrays with an index each
    Given the C# with references "public static int f(int n) { var a = new[] { n, 2 }; var b = new[] { 3 }; for (var i = 0; i < 3; ++i) Swap(ref a, ref b); return a.Length * 10 + b[0]; } static void Swap(ref int[] a, ref int[] b) { (a, b) = (b, a); }"
    When java runs f of 7
    Then it prints "17", as in .NET
    And javap shows the method "static void Swap(int[][], int, int[][], int);"
    And the translation makes no closure

  Scenario: A row outside the array of arrays throws where its reference is bound
    Given the C# with references "public static int f(int n) { var w = new[] { new[] { 1 }, new[] { 2 } }; Skip(ref w[n]); return 7; } static void Skip(ref int[] a) { }"
    When java runs f of 2
    Then it prints "java.lang.ArrayIndexOutOfBoundsException", as in .NET

  Scenario: A span moved on by reference is an object that holds it
    Given a function that reads the first of 3, 5 and 8 through a span passed by reference
    When java runs f of 1
    Then it prints "38", as in .NET
    And javap shows the method "static int Next(Refs$SpanReference);"

  Scenario: A reinterpreted span passed by reference is refused by name
    Given a function that reads the first of 3, 5 and 8 through a span passed by reference whose elements are reinterpreted
    Then the JVM backend refuses it: "a reference to storage in function 'f' is not supported by the JVM backend"
