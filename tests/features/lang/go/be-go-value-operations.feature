@EndToEnd @Layer.go
Feature: Go backend: clamps, equality and order of values
  A clamp of floating-point numbers, and the equality and the order a generic definition uses, are .NET's: of a
  NaN, of the two zeros and of the narrow integers too. What the package gives is what .NET gives, of the C#
  compiler's build of the same source.

  Scenario Outline: Every clamp, equality and order gives what .NET gives
    Given the C# <source>
    When it is translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | source                             | profile |
      | clamps of floating-point numbers   | go1.18  |
      | clamps of floating-point numbers   | go1.27  |
      | equalities and orders of each type | go1.18  |
      | equalities and orders of each type | go1.27  |
      | fixture of generic searches        | go1.18  |
      | fixture of generic searches        | go1.27  |

  Scenario Outline: What the operation is written as
    Given the C# source "public static class S { public static <result> F(<parameters>) => <value>; }"
    When it is translated to Go for "go1.27"
    Then the package contains "<text>"

    Examples:
      | result | parameters         | value                         | text                               |
      | double | double x           | System.Math.Clamp(x, -1.0, 1) | return min(max(x, -1.0), 1.0)      |
      | double | double x           | System.Math.Clamp(x, 0.0, 1)  | return plyClampFloat64(x, 0.0, 1.0) |
      | bool   | int a, int b       | a.CompareTo(b) < 0            | return a < b                       |
      | bool   | double a, double b | a.CompareTo(b) < 0            | return cmp.Compare(a, b) < 0       |

  Scenario: The equality by value of two exceptions is refused
    Given the C# source "using System; public static class S { public static bool F(int k) { Exception a = new Exception(); Exception b = k > 0 ? a : new Exception(); return System.Collections.Generic.EqualityComparer<Exception>.Default.Equals(a, b); } }"
    When its translation to Go for "go1.27" is checked
    Then it is refused with "PLY2151"
