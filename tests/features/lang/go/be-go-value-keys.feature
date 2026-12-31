@EndToEnd @Layer.go
Feature: Go backend: maps keyed by value
  A map or a set keyed by a data class, a pair or a triple finds an equal key, as Kotlin's equals and hashCode do. What
  the package gives is what kotlinc's build of the same source gave on the JVM.

  Scenario Outline: Every call gives what Kotlin gives
    Given the Kotlin functions with maps keyed by value
    When they are translated to Go for "<profile>"
    Then every call gives what kotlinc gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A map keyed by a number stays Go's own
    Given the Kotlin source "data class P(val a: Int)\nfun f(a: Int): Int { val m = mutableMapOf(a to P(a)); return m.size }"
    When it is translated to Go for "go1.27"
    Then the package contains "map[int32]*P"
    And the package does not contain "plyValueMap"
