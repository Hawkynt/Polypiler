@EndToEnd @Layer.go
Feature: Go backend: type tests and casts
  A type test and a cast to a derived class are a type switch on the object, which the root of the
  hierarchy gives as the pointer to its own class. The values are .NET's, of the C# compiler's build of
  the same source.

  Scenario Outline: Tests and casts give what .NET gives
    Given the C# classes with type tests and casts
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: Repeated casts of an object give what .NET gives
    Given the C# classes whose objects are cast more than once
    When they are translated to Go for "<profile>"
    Then the package contains "square := plyShapeToSquare(s)"
    And every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A test of the class of the object is a type switch
    Given the C# source "public class A { public int X; } public class B : A { } public static class S { static A Make() => new B(); public static bool F() => Make() is B; }"
    When it is translated to Go for "go1.27"
    Then the package contains "return plyAAsB(make_()) != nil"

  Scenario: The class of an object is asked for once
    Given the C# source "public class Animal { public int Id; } public class Dog : Animal { public int Age; public int Size; } public static class S { public static int F(Animal a) { if (a is Dog) return ((Dog)a).Age + ((Dog)a).Size; return 0; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "if dog := plyAnimalAsDog(a); dog != nil {"
    And the package contains "+ dog.Size"
    And the package does not contain "plyAnimalToDog("

  Scenario: A variable that gets another object is asked again
    Given the C# source "public class Animal { public int Id; } public class Dog : Animal { public int Age; } public static class S { public static int F(Animal a, Animal b) { var x = ((Dog)a).Age; a = b; return x + ((Dog)a).Age; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "plyAnimalToDog(a).Age"
    And the package does not contain "dog := "

  Scenario: A test of an interface for an exception of the library is refused
    Given the C# source "public interface I { int M(); } public static class S { public static bool F(I i) => i is System.Exception; }"
    When it is checked for Go
    Then it is refused with "PLY2151"
