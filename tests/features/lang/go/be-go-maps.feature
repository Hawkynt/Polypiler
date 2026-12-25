@EndToEnd @Layer.go
Feature: Go backend: maps and sets
  A map no loop walks shows no order and is Go's own map; one that is walked keeps the order its keys were
  inserted in, visits what the loop adds and passes over what it removes. Node and .NET gave the values.

  Scenario Outline: Maps and sets give what node gives
    Given the JavaScript functions of the maps
    When they are translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.21  |
      | go1.27  |

  Scenario Outline: Dictionaries and hash sets give what .NET gives
    Given the C# methods of the maps
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: Every operation of the IR gives what the interpreter gives
    Given the module of every operation on maps
    When they are translated to Go for "go1.27"
    Then every call gives what the interpreter gives

  Scenario: A dictionary no loop walks is Go's map
    Given the C# source "public static class S { public static int F() { var d = new System.Collections.Generic.Dictionary<int, int>(); d[1] = 2; return d.Count; } }"
    When they are translated to Go for "go1.27"
    Then the package contains "map[int32]int32{}"
    And the package does not contain "plyOrderedMap"

  Scenario: A loop that inserts into the dictionary it walks is refused
    Given the C# source "public static class S { public static int F() { var d = new System.Collections.Generic.Dictionary<int, int>(); d[1] = 2; foreach (var k in d.Keys) d[k + 1] = 3; return d.Count; } }"
    When it is checked for Go
    Then it is refused with "PLY2160"
