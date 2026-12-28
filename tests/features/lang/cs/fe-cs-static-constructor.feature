@Layer.core
Feature: Static constructors in C# sources
  The C# frontend imports a static constructor as the initializer of the module (#3737), where nothing
  can show that it runs when the module is loaded and not before the first use of its class.

  Scenario: A static constructor that fills a table is the initializer of the module
    Given the file "Snippet.cs" with content "public static class Snippet { private static readonly byte[] Exp = new byte[4]; static Snippet() { for (var i = 0; i < 4; ++i) Exp[i] = (byte)(1 << i); } public static int F(int i) => Exp[i]; }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out"
    Then the exit code is 0
    And the file "out/Snippet.mjs" contains "initialize();"

  Scenario: An array without an initializer takes the value the static constructor gives it
    Given the file "Snippet.cs" with content "public static class Snippet { private static readonly int[] T; static Snippet() { T = new int[4]; T[1] = 6; } public static int F(int i) => T[i]; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "[0] * 4"

  Scenario: A static constructor that writes the state of another class is refused
    Given the file "Snippet.cs" with content "internal static class A { internal static int N; } public static class Snippet { static Snippet() { A.N = 4; } public static int F() => A.N; }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "a static constructor that reads or writes the static field A_N of another class"

  Scenario: An initializer that reaches a later field through an override is refused
    Given the file "Snippet.cs" with content "internal class B { internal virtual int M() => 1; } internal sealed class C : B { internal override int M() => Snippet.N; } public static class Snippet { private static readonly int X = Make(new C()); internal static int N = 4; private static int Make(B b) => b.M(); public static int F(int i) { N = i; return X; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "reads or writes a static field"
