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
      | body                                                | text                          |
      | for (var i = 0; i < a.Length; ++i) l.Add(a[i] + 1); | l := make([]int32, 0, len(a)) |
      | for (var i = 0; i < 16; ++i) l.Add(a[i] + 1);       | l := make([]int32, 0, 16)     |
      | for (var i = 0; i < n; ++i) l.Add(i);               | l := []int32{}                |
