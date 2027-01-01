@EndToEnd @Layer.go
Feature: Go backend: objects as struct literals
  A constructor that only stores its parameters and constants is a struct literal where the object is
  made, and what any other one stores first is in the literal of the function that makes the object. The
  values are .NET's, of the C# compiler's build of the same source.

  Scenario Outline: Objects are literals and compute what .NET computes
    Given the C# classes of the struct literals
    When they are translated to Go for "<profile>"
    Then the package contains "&Size{Min: 8, Max: 32}"
    And the package does not contain "sizeCtor"
    And every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: Values whose order can be told stay in their order
    Given the C# classes of the struct literals
    When they are translated to Go for "go1.27"
    Then the package contains "t.Second = "
    And every call gives what .NET gives
