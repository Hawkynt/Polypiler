@EndToEnd @Layer.go
Feature: Go backend: copies and fills of arrays
  Go's copy moves what fits and Go slices up to the capacity; a range outside its array is a trap of the IR
  before anything is copied. The values are .NET's, of the C# compiler's build of the source.

  Scenario Outline: Copies and fills give what .NET gives
    Given the C# functions that copy and fill arrays
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: A range past the length traps where the capacity is larger
    Given the functions that copy any range
    When they are translated to Go for "<profile>"
    Then every call gives its outcome

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |
