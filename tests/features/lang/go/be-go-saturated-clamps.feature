@EndToEnd @Layer.go
Feature: Go backend: numbers clamped to the range of an integer
  A floating-point number clamped to the limits of an integer type and converted to it is one conversion that
  saturates. What the package gives is what .NET gives, of the C# compiler's build of the same source.

  Scenario Outline: Every clamp and conversion gives what .NET gives
    Given the C# clamps in front of and behind conversions
    When it is translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: What the clamp is written as
    Given the C# source "public static class S { public static <result> F(<type> x) => <value>; }"
    When it is translated to Go for "go1.27"
    Then the package contains "<text>"

    Examples:
      | result | type   | value                                          | text                                               |
      | byte   | double | (byte)System.Math.Clamp(x, 0.0, 255.0)         | return plyFloatToUint8Sat(x)                       |
      | byte   | double | (byte)(System.Math.Clamp(x, 0, 1) * 255 + 0.5) | return plyFloatToUint8Sat(float64(x*255.0) + 0.5)  |
      | int    | double | System.Math.Clamp((int)x, 0, 255)              | return int32(plyFloatToUint8Sat(x))                |

  Scenario Outline: A clamp to other bounds stays
    Given the C# source "public static class S { public static <result> F(double x) => <value>; }"
    When it is translated to Go for "go1.27"
    Then the package contains "<text>"

    Examples:
      | result | value                                                | text                                         |
      | byte   | (byte)System.Math.Clamp(x, 0.0, 254.0)               | plyClampFloat64(x, 0.0, 254.0)               |
      | byte   | (byte)(System.Math.Clamp(x, -1, 1) * 127.0 + 128.0)  | min(max(x, -1.0), 1.0)                       |
      | byte   | checked((byte)System.Math.Clamp(x, 0, 255))          | plyFloatToUint8Checked(plyClampFloat64(x, 0.0, 255.0)) |
