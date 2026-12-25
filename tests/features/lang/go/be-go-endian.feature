@EndToEnd @Layer.go
Feature: Go backend: words in arrays of bytes
  Go's encoding/binary reads and writes a word of an array at once, in either byte order. The values are
  .NET's, of the C# compiler's build of the source, and node's of a DataView.

  Scenario Outline: Words give what .NET gives
    Given the C# functions that read and write words
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: Words give what node gives
    Given the JavaScript functions that read and write words
    When they are translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: A word past the end writes nothing
    Given the functions of a word at any index
    When they are translated to Go for "<profile>"
    Then every call gives its outcome

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |
