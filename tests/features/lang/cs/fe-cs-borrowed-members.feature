@Layer.core
Feature: Members of a base class that implement an interface in C# sources

  A class may implement an interface by members of its base class, which does not name the interface (#3657).

  Scenario: A property and a method of the base class implement the interface
    Given the file "Shape.cs" with content "public interface I { int P { get; } int M(int k); } public class A { public int P => 3; public int M(int k) => k * P; } public class B : A, I { } public static class Shape { public static int F(int n) { I i = new B(); return i.P + i.M(n); } }"
    When I run "polypiler translate Shape.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Shape.cs" contains "public override int P => 3;"
    And the file "out/Shape.cs" contains "public override int M(int k) => base.M(k);"

  Scenario: A sealed override cannot be overridden again
    Given the file "Shape.cs" with content "public interface I { int M(int k); } public class A { public virtual int M(int k) => k; } public class B : A { public sealed override int M(int k) => 2; } public class C : B, I { } public static class Shape { public static int F(int n) => n; }"
    When I run "polypiler translate Shape.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a sealed override of a base class that implements I.M"
