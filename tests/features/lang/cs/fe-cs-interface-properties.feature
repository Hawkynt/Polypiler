@Layer.core
Feature: Automatic properties that implement an interface in C# sources

  An automatic property that implements a property of an interface imports as a private field with
  accessors. The class reads the field, other code calls the accessors (#3651).

  Scenario: A table behind an interface imports
    Given the file "Book.cs" with content "public interface IBook { int Dimensions { get; } byte[] Lengths { get; } } public class Page : IBook { public int Dimensions { get; } = 8; public byte[] Lengths { get; } = { 1, 5, 4 }; } public static class Book { public static int F(int i) { IBook b = new Page(); return b.Dimensions * b.Lengths[i]; } }"
    When I run "polypiler translate Book.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Book.cs" contains "_dimensions"

  Scenario: A virtual automatic property is refused
    Given the file "Book.cs" with content "public interface IBook { int P { get; } } public class Page : IBook { public virtual int P { get; } = 8; } public static class Book { public static int F() { IBook b = new Page(); return b.P; } }"
    When I run "polypiler translate Book.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a virtual, abstract or overriding property"
