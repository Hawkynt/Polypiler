@Layer.core
Feature: Choices between objects of several classes in C# sources
  A conditional or a switch expression whose arms are objects of several classes gives their base class or
  interface (#3964).

  Scenario: A factory returns the object of each arm
    Given the file "Snippet.cs" with content "public abstract class Shape { public abstract int Area(); } public sealed class Square : Shape { public override int Area() => 4; } public sealed class Line : Shape { public override int Area() => 0; } public static class Snippet { private static Shape Make(int n) => n switch { 1 => new Square(), _ => new Line() }; public static int F(int n) => Make(n).Area(); }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "return new Square()"
    And the file "out/Snippet.cs" contains "return new Line()"

  @EndToEnd
  Scenario: The object chosen is the one that is called
    Given the C# method "private abstract class A { public abstract int V(); } private sealed class B : A { public override int V() => 1; } private sealed class C : A { public override int V() => 2; } public static int F(int n) { A a = n > 2 ? new B() : new C(); A b = n > 5 ? new B() : new C(); return a.V() * 10 + b.V(); }"
    When it is translated and node calls F(3)
    Then the result is 12
