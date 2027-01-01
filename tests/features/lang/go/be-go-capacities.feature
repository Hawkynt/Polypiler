@EndToEnd @Layer.go
Feature: Go backend: slices made with their capacity
  A slice all of whose appends are counted is made with room for them. What the package gives is what .NET gives, of
  the C# compiler's build of the same source.

  Scenario Outline: Every call gives what .NET gives
    Given the C# methods that build lists of known lengths
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: What a list is made as
    Given the C# source "public static class S { public static int[] F(int[] a, int n) { var l = new System.Collections.Generic.List<int>(); <body> return l.ToArray(); } }"
    When they are translated to Go for "go1.27"
    Then the package contains "<text>"

    Examples:
      | body                                                 | text                          |
      | for (var i = 0; i < a.Length; ++i) l.Add(a[i] + 1);  | l := make([]int32, 0, len(a)) |
      | for (var i = 0; i < 16; ++i) l.Add(a[i] + 1);        | l := make([]int32, 0, 16)     |
      | for (var i = 0; i < n; ++i) l.Add(i);                | l := []int32{}                |
      | for (var i = 3; i >= 0; --i) l.Add(a[i]);            | l := make([]int32, 0, 4)      |
      | for (var i = a.Length - 1; i >= 0; --i) l.Add(a[i]); | l := make([]int32, 0, len(a)) |
      | for (var i = n; i >= 0; --i) l.Add(i);               | l := []int32{}                |

  Scenario: Zeros are not stored into a new array
    Given the C# source "public static class S { public static int[] F(int n) { var l = new int[8]; for (var i = 0; i < 8; ++i) l[i] = 0; l[n] = 1; return l; } }"
    When they are translated to Go for "go1.27"
    Then the package does not contain "for "

  Scenario: A loop that ends behind the array stays
    Given the C# source "public static class S { public static int[] F(int n) { var l = new int[8]; for (var i = 0; i < 9; ++i) l[i] = 0; l[n] = 1; return l; } }"
    When they are translated to Go for "go1.27"
    Then the package contains "for "
