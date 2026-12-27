@Layer.core
Feature: Default parameter values and named arguments of C# sources
  A call of the IR passes one argument per parameter, in parameter order. The C# frontend puts a
  named argument in the place of its parameter and the constant of the declaration in the place of an
  argument the call leaves out, and refuses names that would change the order of effects (#2893).

  Scenario: A call that leaves an argument out passes the default
    Given the file "Snippet.cs" with content "public static class Snippet { public static int Add(int a, int b = 5) => a + b; public static int F(int a) => Add(a); }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out --opt none"
    Then the exit code is 0
    And the file "out/Snippet.mjs" contains "Add(a, 5)"

  Scenario: C# written back keeps the optional parameter
    Given the file "Snippet.cs" with content "public static class Snippet { public static int Add(int a, int b = 5) => a + b; }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "int b = 5"

  Scenario: Named arguments whose effects would change order are refused
    Given the file "Snippet.cs" with content "public static class Snippet { static int s; static int N() => ++s; static int Sub(int a, int b) => a - b; public static int F() => Sub(b: N(), a: N()); }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "named arguments with effects in an order other than that of the parameters"
