@EndToEnd @Layer.go
Feature: Go backend: parameters passed by reference
  A parameter passed by ref, out or in is a pointer, called with the address of the variable, the element of an
  array or the field. The values are .NET's, of the C# compiler's build of the same source; those of the modules no
  C# source gives are the interpreter's.

  Scenario Outline: References give what .NET gives
    Given the C# functions that pass variables, elements and fields by reference
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: References to structs and to strings that may be null
    Given the module of references no C# source gives
    When they are translated to Go for "<profile>"
    Then every call gives what the interpreter gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A position passed by reference is a pointer
    Given the C# source "public static class S { static int Next(byte[] data, ref int pos) { var b = data[pos]; pos += 1; return b; } public static int F(byte[] data) { var pos = 0; return Next(data, ref pos) + Next(data, ref pos); } }"
    When it is translated to Go for "go1.27"
    Then the package contains "func next(data []uint8, pos *int32) int32 {"
    And the package contains "*pos++"
    And the package contains "next(data, &pos) + next(data, &pos)"

  Scenario: An element of a list is refused
    Given a module that passes an element of a list by reference
    When it is checked for Go
    Then it is refused with "'reference to an element of a list' cannot be expressed in Go profile 'go1.27'"
