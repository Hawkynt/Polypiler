@EndToEnd @Layer.go
Feature: Go backend: bounded pointers
  A pointer is the slice it points into and a position in it, which it has only where it is moved. The values are
  .NET's, of the C# compiler's build of the same source; an access outside its region, undefined in C#, panics.

  Scenario Outline: Every call of the pointer fixture in bounds gives what .NET gives
    Given the C# fixture of pointers
    When it is translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: Pointers that move between buffers, are passed on and point to variables
    Given the C# kernels written with pointers
    When it is translated to Go for "<profile>"
    Then every call gives what .NET gives
    And every call that leaves its region panics

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: An access outside the region panics
    Given the C# fixture of pointers
    When it is translated to Go for "go1.27"
    Then reading element 3 of 3 through a pointer traps with "index out of range"
    And every call that leaves its region panics

  Scenario: The published vectors of FNV-1a
    Given the C# fixture of FNV-1a written with pointers
    When it is translated to Go for "go1.27"
    Then every call gives what .NET gives

  Scenario: A clause catches an index outside of a pinned element
    Given a C# function that catches an index outside of a pinned element
    When it is translated to Go for "go1.27"
    Then every call gives the value or the caught -1

  Scenario: A walk over a pinned array indexes the array
    Given the C# source "public static class S { public static unsafe int F(int[] a, int n) { int t = 0; fixed (int* p = a) { for (int i = 0; i < n; i++) t += p[i]; } return t; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "a[i]"
    And the package does not contain "unsafe"

  Scenario: A pointer of bytes into an array of integers is refused
    Given the C# source "public static class S { public static unsafe int F(int[] a) { fixed (int* p = a) { byte* b = (byte*)p; return b[1]; } } }"
    When it is checked for Go
    Then it is refused with "PLY2151"
    And it is refused with "a pointer of u8 into an array of i32"
