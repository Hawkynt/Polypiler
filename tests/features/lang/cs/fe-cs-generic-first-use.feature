@Layer.core
Feature: The first use of a generic class in C# sources
  A call or a method group may be the first thing that names an instantiation of a generic class (#3487).

  Scenario: A method called on a new object
    Given the file "D.cs" with content "public sealed class Box<T> { private readonly T _kept; public Box(T kept) { _kept = kept; } public T Get() => _kept; } public static class D { public static int F(int n) => new Box<int>(n).Get(); }"
    When I run "polypiler translate D.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/D.cs" contains "(n).Get()"

  Scenario: A class outside the subset is still refused
    Given the file "D.cs" with content "public sealed class Box<T> { public static int Made; private readonly T _kept; public Box(T kept) { _kept = kept; } public T Get() => _kept; } public static class D { public static int F(int n) => new Box<int>(n).Get(); }"
    When I run "polypiler translate D.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a static field of a generic class"
