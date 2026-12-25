@EndToEnd @Layer.go
Feature: Go backend: names of functions
  Go exports a function by the case of its first letter, so two functions of the source can have one
  Go name (#3096). The one the source calls so keeps it; where none is called so, nothing tells a
  caller which one it is, and the module is refused.

  Scenario: Two functions that differ in the case of a letter are two Go functions
    Given the C# source "public static class S { public static int fFunc(int a) => a + 1; public static int FFunc(int a) => fFunc(a) * 10; }"
    When it is translated to Go
    Then the package contains "func FFunc(a int32) int32 {"
    And the package contains "func FFunc2(a int32) int32 {"
    And "FFunc" of 2 is 30 and of 3 is 40
    And "fFunc" of 2 is 3 and of 3 is 4

  Scenario: Two functions neither of which has the Go name are refused
    Given the C# source "public static class S { public static int get_id(int a) => a; public static int getId(int a) => -a; }"
    When it is checked for Go
    Then it is refused with "PLY2172"
