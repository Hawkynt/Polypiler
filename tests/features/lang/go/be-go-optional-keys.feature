@EndToEnd @Layer.go
Feature: Go backend: maps with nullable keys
  A map or a set with a nullable key holds null as one key among the others, in the order of insertion and in that of the
  JVM's table. What the package gives is what kotlinc's build of the same source gave on the JVM.

  Scenario Outline: Every call gives what Kotlin gives
    Given the Kotlin functions with nullable keys
    When they are translated to Go for "<profile>"
    Then every call gives what kotlinc gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A map without a nullable key stays as it was
    Given the Kotlin source "fun f(a: Int): Int { val m = mutableMapOf(a to 1); return m.size }"
    When it is translated to Go for "go1.27"
    Then the package contains "map[int32]int32"
    And the package does not contain "plyOptionalKey"
