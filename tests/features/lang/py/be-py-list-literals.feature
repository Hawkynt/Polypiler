@Layer.core
Feature: List literals in Python
  A list literal of the IR is a list display of its operands in Python, and a _PlyList of that
  display where the lists of the module count their changes (#1794).

  Scenario Outline: A list literal is a list display of its operands
    Given a function returning the list literal of <operands>
    When it is translated to python
    Then the function returns <display>

    Examples:
      | operands | display   |
      | none     | []        |
      | 7        | [7]       |
      | 1, 2, 3  | [1, 2, 3] |

  Scenario: Where lists count their changes the literal is a versioned list
    Given a module with a checked loop that adds to the list it walks
    And a function returning the list literal of 1, 2
    When it is translated to python
    Then the function returns _PlyList([1, 2])
