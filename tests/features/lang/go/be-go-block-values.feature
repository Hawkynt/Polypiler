@EndToEnd @Layer.go
Feature: Go backend: statements inside an expression
  An assignment or a step inside an expression stands in front of the statement that holds the expression, in
  the branch or the pass of a loop that evaluates it; what was read before it waits in a variable. The values
  are node's, and .NET's, of the C# compiler's build of the same source.

  Scenario Outline: Assignments inside expressions give what node gives
    Given the JavaScript functions that assign inside an expression
    When they are translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: Compound assignments whose right side changes the target give what .NET gives
    Given the C# compound assignments
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A lambda with a parameter is called, not written in place
    Given a module that calls a lambda of one parameter where it is made
    When it is translated to Go for "go1.27"
    Then the package contains "return fLambda(x)"
