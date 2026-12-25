@EndToEnd @Layer.go
Feature: Go backend: identity of two arrays
  Go compares a slice with nil alone. Two arrays are one where their first elements have one address; an
  array without elements gets room for one, so that it has an address of its own. The values are node's.

  Scenario Outline: Arrays are told apart as in node
    Given the JavaScript functions that compare arrays
    When they are translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: Null is one with null alone
    Given the functions that compare arrays that may be null
    When they are translated to Go for "<profile>"
    Then every call gives its value

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: Two empty arrays a caller gives are no guess
    Given the JavaScript functions that compare arrays
    When they are translated to Go for "go1.27"
    Then the call with two empty arrays panics with "identity of two empty arrays"
