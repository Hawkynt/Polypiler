@Layer.core
Feature: Explicit implementations of properties in C# sources
  The C# frontend imports an explicit implementation of a property of an interface as it imports one of
  a method, and refuses one that shares its name with another member of its class (#3313).

  Scenario: A property of an interface beside a wider property
    Given the file "Snippet.cs" with content "public interface I { uint P { get; } } public sealed class A : I { public ulong Q => 7UL; uint I.P => (uint)this.Q; } public static class Snippet { public static uint F() { I i = new A(); return i.P; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "public uint P => unchecked((uint)this.Q);"

  Scenario: An explicit implementation beside a public member of its name is refused
    Given the file "Snippet.cs" with content "public interface I { int M(); } public sealed class A : I { int I.M() => 1; public int M() => 2; } public static class Snippet { public static int F() { var a = new A(); I i = a; return i.M() * 10 + a.M(); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "an explicit implementation beside a member of its name, M"
