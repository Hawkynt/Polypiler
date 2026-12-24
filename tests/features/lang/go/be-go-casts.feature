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

  Scenario: A test of the class of the object is a type switch
    Given the C# source "public class A { public int X; } public class B : A { } public static class S { static A Make() => new B(); public static bool F() => Make() is B; }"
    When it is translated to Go for "go1.27"
    Then the package contains "return plyAAsB(make_()) != nil"

  Scenario: A test of an interface is refused
    Given the C# source "public interface I { int M(); } public class A { public int X; } public class B : A, I { public int M() => 1; } public static class S { public static bool F(A a) => a is I; }"
    When it is checked for Go
    Then it is refused with "PLY2150"
