@Layer.core
Feature: Optional references

  Scenario Outline: An optional holds a reference of every kind
    Given an IR function that returns some of a <kind> or none
    When the module is verified and interpreted
    Then the verifier reports nothing, some gives the reference itself and none gives none

    Examples:
      | kind     |
      | map      |
      | list     |
      | array    |
      | object   |
      | string   |
      | function |

  Scenario: Some keeps the reference, so a change through it is seen
    Given a list held as some in an optional
    When the list is changed after it was made optional
    Then unwrapping the optional sees the change

  Scenario: An optional of an optional is refused
    Given the IR type "list<i32>??", an optional of an optional
    When the module is verified
    Then the verifier reports "an optional of the type list<i32>?"

  Scenario: An optional of void is refused
    Given the IR type "void?", an optional of void
    When the module is verified
    Then the verifier reports "an optional of the type void"
