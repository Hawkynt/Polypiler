@Layer.core
Feature: The DIR interpreter
  DirInterpreter runs a DIR function directly. Every operation is the tree's, evaluated by the shared
  operation semantics of IrInterpreter, so a trap is the tree's trap; the interpreter adds block
  parameters, terminators and a step budget.

  Scenario Outline: The sum loop
    Given the DIR function sum of the core feature
    When DirInterpreter runs it with n = <n>
    Then it returns <r>

    Examples:
      | n  | r  |
      | 0  | 0  |
      | 1  | 0  |
      | 10 | 45 |

  Scenario: A division by zero traps as in the tree
    Given a DIR function returning "div.i32 a, b"
    When it runs with a = 7 and b = 0
    Then it raises the trap DivideByZero

  Scenario: The step budget stops an endless loop
    Given a DIR block "loop(): jump loop()"
    When it runs with a budget of 1000 steps
    Then PLY4105 is reported
