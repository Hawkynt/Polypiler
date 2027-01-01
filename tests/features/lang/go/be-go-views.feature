@EndToEnd @Layer.go
Feature: Go backend: views
  A view of an array is a Go slice of the same memory. Go slices up to the capacity and copies what fits,
  so a part and a copy test their range first. The C# compiler and node gave the values.

  Scenario Outline: The views of C# are slices that trap where .NET throws
    Given the C# fixture "<fixture>"
    When it is translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | fixture      | profile |
      | Spans        | go1.18  |
      | Spans        | go1.21  |
      | Spans        | go1.27  |
      | Adler32Span  | go1.27  |
      | MemoryHolder | go1.18  |
      | MemoryHolder | go1.27  |

  Scenario Outline: subarray shares, slice copies, set and fill write in place
    Given the JavaScript fixture "<fixture>"
    When it is translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | fixture    | profile |
      | views.mjs  | go1.18  |
      | views.mjs  | go1.27  |
      | window.mjs | go1.27  |

  Scenario: A part behind the length but inside the capacity panics
    Given the C# source "public static class S { public static int F(byte[] d, int n) { System.Span<byte> v = d; var w = v.Slice(0, 4); return w.Slice(0, n).Length; } }"
    When it is translated to Go for "go1.27"
    Then F of 16 bytes and 4 gives 4
    And F of 16 bytes and 5 traps with an argument out of range

  Scenario Outline: Every operation on every element type runs as .NET runs it
    Given the C# methods of the views of every element type
    When it is translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A volatile view is refused
    Given a function that reads a volatile view
    When it is checked for Go
    Then it is refused with "PLY2150"
