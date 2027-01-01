@EndToEnd @Layer.go
Feature: Go backend: maps in the order of the JVM
  A HashMap or a HashSet of Kotlin that is walked shows the order of the JVM's table: by bucket, in each in the order the
  keys came. What the package gives is what kotlinc's build of the same source gave on the JVM.

  Scenario Outline: Every call gives what the JVM gives
    Given the Kotlin functions that walk a HashMap or a HashSet
    When they are translated to Go for "<profile>"
    Then every call gives what the JVM gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: The fixture of the order gives what kotlinc has recorded
    Given the Kotlin fixture "JavaHashOrder"
    When it is translated to Go for "<profile>"
    Then every call gives what kotlinc has recorded

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A map no loop walks is Go's own
    Given the Kotlin source "fun f(a: Int): Int { val m = HashMap<Int, Int>(16); m[a] = 1; return m.size }"
    When it is translated to Go for "go1.27"
    Then the package contains "map[int32]int32{}"
    And the package does not contain "plyHashMap"

  Scenario: A change behind the last key traps at the step that ends the loop, as the IR asks
    Given the Kotlin source "fun f(a: Int): Int { val m = HashMap<Int, Int>(); m[1] = 1; m[2] = 2; var n = 0; for (k in m.keys) { n += k; if (k == a) m[k + 5] = 1 }; return n }"
    When it is translated to Go for "go1.27"
    Then "f" of 2 is "trap: collection modified" and of 3 is "3"

  Scenario: A ninth key in one bucket of a large table is refused
    Given the Kotlin source "fun f(a: Int): Int { val m = HashMap<Int, Int>(64); for (i in 1..a) m[i * 1024] = i; var n = 0; for (k in m.keys) n++; return n }"
    When it is translated to Go for "go1.27"
    Then "f" of 8 is "8" and of 9 is "trap: unsupported operation"
