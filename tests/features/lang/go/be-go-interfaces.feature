@EndToEnd @Layer.go
Feature: Go backend: interfaces
  An interface of the source is one of Go, and its value is the object itself or nil. What the package gives is
  what .NET gives, of the C# compiler's build of the same source.

  Scenario Outline: Calls through an interface give what .NET gives
    Given the C# interfaces and the classes that implement them
    When they are translated to Go for "<profile>"
    Then the package contains "type IBlock interface {"
    And the package contains "return b.ID()"
    And every call gives what .NET gives
    And a call on null runs none of its arguments, as the IR states

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A null object of a class is a null interface
    Given the C# source "public interface I { int M(); } public sealed class A : I { public int M() => 1; } public static class S { public static bool F(A a) { I i = a; return i == null; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "plyAAsI(a)"

  Scenario: Two methods of one hierarchy for one method of an interface are refused
    Given a class and its base class that each implement the method of an interface
    When it is checked for Go
    Then it is refused with "PLY2150"
