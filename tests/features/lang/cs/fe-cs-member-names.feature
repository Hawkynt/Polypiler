@Layer.core
Feature: Overloads beside members that end in a number in C# sources
  The function of an overload takes no name of a declared member (#3070).

  Scenario: An overload beside a method of its numbered name is imported
    Given the file "Snippet.cs" with content "public class A { public int Get() => 1; public int Get(int x) => x; public int Get2() => 3; } public static class S { public static int F() { var a = new A(); return a.Get() + a.Get(2) + a.Get2(); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And stderr is empty

  Scenario: A generic method beside such overloads is still refused
    Given the file "Snippet.cs" with content "public class A { public int Get() => 1; public int Get<T>(int x) => x; public int Get2() => 3; } public static class S { public static int F() => new A().Get2(); }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a generic method"
