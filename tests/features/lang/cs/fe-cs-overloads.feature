@Layer.core
Feature: Overloaded methods of C# sources
  A function of the IR has a name of its own. The C# frontend calls the overload the C# compiler bound,
  names every overload but one after its parameters, and refuses overloads of a generic, a native or an
  intrinsic method (#2902).

  Scenario: Each call reaches the overload the compiler bound
    Given the file "Snippet.cs" with content "public static class Snippet { public static int G(int a) => a; public static int G(long a) => 7; public static int F(int a) => G(a) + G(1L); }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out --opt none"
    Then the exit code is 0
    And the file "out/Snippet.mjs" contains "G_i64("

  Scenario: C# written back has the overloads of the source
    Given the file "Snippet.cs" with content "public static class Snippet { public static int G(int a) => a; public static int G(int a, int b) => a + b; }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "int G(int a, int b)"

  Scenario: An overload that is generic is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int G(int a) => a; public static int G<T>(T a, int b) => b; }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "overloading of the generic, native or intrinsic method G"
