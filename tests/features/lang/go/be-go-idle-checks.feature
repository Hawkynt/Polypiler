@EndToEnd @Layer.go
Feature: Go backend: checks that cannot fail
  A check whose answer is known is not written. What the package gives, traps included, is what .NET gives, of the
  C# compiler's build of the same source.

  Scenario Outline: Every call gives what .NET gives
    Given the C# <cases>
    When it is translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | cases                                | profile |
      | calls on objects that may be missing | go1.18  |
      | calls on objects that may be missing | go1.27  |
      | divisions of numbers at the limits   | go1.18  |
      | divisions of numbers at the limits   | go1.27  |
      | checked operations at the limits     | go1.18  |
      | checked operations at the limits     | go1.27  |
      | loads and stores in parts of views   | go1.18  |
      | loads and stores in parts of views   | go1.27  |

  Scenario Outline: What a call on an object is written as
    Given the C# source "public sealed class R { int f; public int Skip(int n) { if (n == 0) return 0; f += n; return f; } } public static class S { public static int F(R r) { <body> } }"
    When it is translated to Go for "go1.27"
    Then the package contains "<text>"

    Examples:
      | body                            | text                         |
      | r.Skip(0); return r.Skip(1);    | return r.Skip(1)             |
      | return r.Skip(0);               | return plyNotNilR(r).Skip(0) |

  Scenario Outline: What a division is written as
    Given the C# source "public static class S { public static int F(int x, int y, byte[] b) { <body> } }"
    When it is translated to Go for "go1.27"
    Then the package contains "<text>"

    Examples:
      | body                                                    | text                         |
      | return 8 / x;                                           | return 8 / x                 |
      | return x % b.Length;                                    | return x % int32(len(b))     |
      | if (y <= 0) throw new System.Exception(); return x / y; | return x / y                 |
      | return x / y;                                           | return plyDivInt32(x, y)     |
      | return int.MinValue / x;                                | plyDivInt32(-2147483648, x)  |

  Scenario Outline: What a checked operation is written as
    Given the C# source "public static class S { public static int F(int x, long n) { <body> } }"
    When it is translated to Go for "go1.27"
    Then the package contains "<text>"

    Examples:
      | body                                                     | text                             |
      | if (x > 99) return 0; return checked(x + 12);            | return x + 12                    |
      | if (n < 0 \|\| n > 9) return 0; return checked((int)n);  | return int32(n)                  |
      | return checked(x + 12);                                  | return plyAddCheckedInt32(x, 12) |
      | return checked((int)n);                                  | return plyConvInt64ToInt32(n)    |

  Scenario Outline: What a load from a part is written as
    Given the C# source "using System; using System.Buffers.Binary; public static class S { public static uint F(ReadOnlySpan<byte> h, int i) => BinaryPrimitives.ReadUInt32LittleEndian(<part>); }"
    When it is translated to Go for "go1.27"
    Then the package contains "<text>"

    Examples:
      | part              | text                                                |
      | h.Slice(5)        | return plyLoadLittleUint32(h, 5)                    |
      | h.Slice(i * 4, 4) | return plyLoadLittleUint32(h, int(i*4))             |
      | h.Slice(i, 8)     | plyLoadLittleUint32(plySliceUint8(h, int(i), 8), 0) |
