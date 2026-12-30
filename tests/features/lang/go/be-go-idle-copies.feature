@EndToEnd @Layer.go
Feature: Go backend: copies nobody needs
  What goes from a list to an array or back is copied, unless nobody else holds it or it is only read. What the package
  gives is what .NET gives, of the C# compiler's build of the same source.

  Scenario Outline: Every call gives what .NET gives
    Given the C# methods that hand arrays and lists on
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: What an array of a list is
    Given the C# source "using System.Collections.Generic; public static class S { static List<int> held = new List<int>(); static List<int> Made(int n) { var l = new List<int>(); <kept> l.Add(n); l.Add(n); return l; } public static int[] F(int n) { var a = Made(n).ToArray(); a[0] = 5; return a; } }"
    When they are translated to Go for "go1.27"
    Then the package contains "<text>"

    Examples:
      | kept      | text                        |
      |           | a := made(n)                |
      | held = l; | a := slices.Clone(*made(n)) |
