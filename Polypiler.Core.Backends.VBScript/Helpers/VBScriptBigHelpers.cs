using System;
using System.Collections.Generic;

namespace Polypiler.Core.Backends.VBScript;

/// <summary>
/// The integers of any size (#3499). A value whose magnitude is at most 2^53 - 1 is a number, which a
/// <c>Double</c> holds exactly; any other an array: the sign, 1 or -1, then the limbs of 24 bits from
/// the lowest, the last not 0. A value has one form only, so <c>IsArray</c> tells the two apart. The
/// product of two limbs has 48 bits, so 16 of them and what a column carries stay below 2^53.
/// Products and quotients follow Knuth, The Art of Computer Programming 2, 4.3.1, algorithms M and D.
/// </summary>
internal static class VBScriptBigHelpers {

  /// <summary>The largest magnitude held as a number, 2^53 - 1.</summary>
  public const long LargestNumber = 9007199254740991;

  public const string Limbs = "ply_big_limbs";
  public const string Normalized = "ply_big_norm";
  public const string CompareMagnitudes = "ply_big_ucmp";
  public const string Compare = "ply_big_cmp";
  public const string Sum = "ply_big_sum";
  public const string Add = "ply_big_add";
  public const string Subtract = "ply_big_sub";
  public const string Multiply = "ply_big_mul";
  public const string DivideMagnitudes = "ply_big_udiv";
  public const string Divide = "ply_big_div";
  public const string Remainder = "ply_big_rem";
  public const string TwosComplement = "ply_big_twos";
  public const string FromTwosComplement = "ply_big_signed";
  public const string And = "ply_big_and";
  public const string Or = "ply_big_or";
  public const string Xor = "ply_big_xor";
  public const string ShiftLeft = "ply_big_shl";
  public const string ShiftRight = "ply_big_shr";
  public const string Negate = "ply_big_neg";
  public const string Low = "ply_big_low";
  public const string Fit = "ply_big_fit";
  public const string Fit64 = "ply_big_fit64";
  public const string Remainder64 = "ply_big_rem64";
  public const string FromFloat = "ply_big_f2l";
  public const string Rotate64 = "ply_big_rotl64";
  public const string Absolute = "ply_big_abs";
  public const string Least = "ply_big_min";
  public const string Greatest = "ply_big_max";
  public const string Text = "ply_big_text";
  public const string PaddedText = "ply_big_pad";
  public const string ArrayEquals = "ply_big_arr_eq";
  public const string IndexOf = "ply_big_index";
  public const string ToDouble = "ply_big_dbl";
  public const string Of = "ply_big_of";

  /// <summary>The helpers each helper calls.</summary>
  public static IReadOnlyDictionary<string, string[]> Dependencies { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal) {
    [Compare] = [CompareMagnitudes],
    [Sum] = [CompareMagnitudes, Normalized],
    [Add] = [Limbs, Sum],
    [Subtract] = [Limbs, Sum],
    [Multiply] = [Limbs, Normalized],
    [DivideMagnitudes] = [CompareMagnitudes, Normalized],
    [Divide] = [Limbs, DivideMagnitudes],
    [Remainder] = [Limbs, DivideMagnitudes],
    [TwosComplement] = [Limbs],
    [FromTwosComplement] = [Normalized],
    [And] = [Limbs, TwosComplement, FromTwosComplement, Normalized],
    [Or] = [Limbs, TwosComplement, FromTwosComplement],
    [Xor] = [Limbs, TwosComplement, FromTwosComplement],
    [ShiftLeft] = [Limbs, Normalized, ShiftRight],
    [ShiftRight] = [ShiftLeft, Normalized],
    [Fit64] = [Compare, VBScriptHelpers.I64, VBScriptHelpers.U64],
    [Remainder64] = [Remainder],
    [FromFloat] = [Of, Compare, VBScriptHelpers.I64, VBScriptHelpers.U64],
    [Rotate64] = [VBScriptHelpers.Lo32, VBScriptHelpers.Hi32, VBScriptHelpers.Join64],
    [Absolute] = [Compare, Negate],
    [Least] = [Compare],
    [Greatest] = [Compare],
    [Text] = [Limbs],
    [PaddedText] = [Text],
    [ArrayEquals] = [Compare],
    [IndexOf] = [Compare],
    [Of] = [Normalized]
  };

  /// <summary>The order the helpers are written in.</summary>
  public static IReadOnlyList<string> Order { get; } = [
    Limbs, Normalized, CompareMagnitudes, Compare, Sum, Add, Subtract, Negate, Multiply, DivideMagnitudes, Divide, Remainder,
    TwosComplement, FromTwosComplement, And, Or, Xor, ShiftLeft, ShiftRight, Low, Fit, Fit64, Remainder64, FromFloat, Rotate64,
    Absolute, Least, Greatest, Text, PaddedText, ArrayEquals, IndexOf, ToDouble, Of
  ];

  /// <summary>The text of each helper.</summary>
  public static IReadOnlyDictionary<string, string> Bodies { get; } = new Dictionary<string, string>(StringComparer.Ordinal) {
    [Limbs] = """
      Function ply_big_limbs(ByVal x)
        Dim s, h
        If IsArray(x) Then
          ply_big_limbs = x
          Exit Function
        End If
        s = 1
        x = CDbl(x)
        If x < 0 Then
          s = -1
          x = -x
        End If
        If x = 0 Then
          ply_big_limbs = Array(1)
        ElseIf x < 16777216.0 Then
          ply_big_limbs = Array(s, x)
        Else
          h = Int(x / 16777216.0)
          x = x - h * 16777216.0
          If h < 16777216.0 Then
            ply_big_limbs = Array(s, x, h)
          Else
            ply_big_limbs = Array(s, x, h - Int(h / 16777216.0) * 16777216.0, Int(h / 16777216.0))
          End If
        End If
      End Function
      """,
    [Normalized] = """
      Function ply_big_norm(ByRef r, ByVal s)
        Dim n
        n = UBound(r)
        Do While n > 0
          If r(n) <> 0 Then Exit Do
          n = n - 1
        Loop
        If n = 0 Then
          ply_big_norm = 0
        ElseIf n = 1 Then
          ply_big_norm = s * CDbl(r(1))
        ElseIf n = 2 Then
          ply_big_norm = s * (r(2) * 16777216.0 + r(1))
        ElseIf n = 3 And r(3) < 32 Then
          ply_big_norm = s * ((r(3) * 16777216.0 + r(2)) * 16777216.0 + r(1))
        Else
          If n < UBound(r) Then ReDim Preserve r(n)
          r(0) = s
          ply_big_norm = r
        End If
      End Function
      """,
    [CompareMagnitudes] = """
      Function ply_big_ucmp(ByRef a, ByRef b)
        Dim i
        ply_big_ucmp = 0
        If UBound(a) <> UBound(b) Then
          ply_big_ucmp = Sgn(UBound(a) - UBound(b))
          Exit Function
        End If
        For i = UBound(a) To 1 Step -1
          If a(i) <> b(i) Then
            ply_big_ucmp = Sgn(a(i) - b(i))
            Exit Function
          End If
        Next
      End Function
      """,
    [Compare] = """
      Function ply_big_cmp(ByRef a, ByRef b)
        If Not IsArray(a) Then
          If IsArray(b) Then ply_big_cmp = -b(0) Else ply_big_cmp = Sgn(CDbl(a) - b)
        ElseIf Not IsArray(b) Then
          ply_big_cmp = a(0)
        ElseIf a(0) <> b(0) Then
          ply_big_cmp = a(0)
        Else
          ply_big_cmp = a(0) * ply_big_ucmp(a, b)
        End If
      End Function
      """,
    [Sum] = """
      Function ply_big_sum(ByRef a, ByRef b)
        Dim r, i, n, m, t, c
        n = UBound(a)
        m = UBound(b)
        If a(0) <> b(0) Then
          t = ply_big_ucmp(a, b)
          If t = 0 Then
            ply_big_sum = 0
            Exit Function
          End If
          If t < 0 Then
            ply_big_sum = ply_big_sum(b, a)
            Exit Function
          End If
        End If
        If n < m Then
          ply_big_sum = ply_big_sum(b, a)
          Exit Function
        End If
        ReDim r(n + 1)
        c = 0
        If a(0) = b(0) Then
          For i = 1 To n
            t = a(i) + c
            If i <= m Then t = t + b(i)
            c = 0
            If t >= 16777216.0 Then
              t = t - 16777216.0
              c = 1
            End If
            r(i) = t
          Next
        Else
          For i = 1 To n
            t = a(i) - c
            If i <= m Then t = t - b(i)
            c = 0
            If t < 0 Then
              t = t + 16777216.0
              c = 1
            End If
            r(i) = t
          Next
          c = 0
        End If
        r(n + 1) = c
        ply_big_sum = ply_big_norm(r, a(0))
      End Function
      """,
    [Add] = """
      Function ply_big_add(ByRef a, ByRef b)
        Dim r, x, y
        If Not IsArray(a) Then
          If Not IsArray(b) Then
            r = CDbl(a) + b
            If Abs(r) <= 9007199254740991.0 Then
              ply_big_add = r
              Exit Function
            End If
          End If
        End If
        x = ply_big_limbs(a)
        y = ply_big_limbs(b)
        ply_big_add = ply_big_sum(x, y)
      End Function
      """,
    [Subtract] = """
      Function ply_big_sub(ByRef a, ByRef b)
        Dim r, x, y
        If Not IsArray(a) Then
          If Not IsArray(b) Then
            r = CDbl(a) - b
            If Abs(r) <= 9007199254740991.0 Then
              ply_big_sub = r
              Exit Function
            End If
          End If
        End If
        x = ply_big_limbs(a)
        y = ply_big_limbs(b)
        y(0) = -y(0)
        ply_big_sub = ply_big_sum(x, y)
      End Function
      """,
    [Negate] = """
      Function ply_big_neg(ByVal x)
        If IsArray(x) Then x(0) = -x(0) Else x = 0.0 - x
        ply_big_neg = x
      End Function
      """,
    [Multiply] = """
      Function ply_big_mul(ByRef a, ByRef b)
        Dim r, x, y, i, k, n, m, lo, hi, last, s, c, t
        If Not IsArray(a) Then
          If Not IsArray(b) Then
            r = CDbl(a) * b + 0.0
            If Abs(r) <= 9007199254740991.0 Then
              ply_big_mul = r
              Exit Function
            End If
          End If
        End If
        x = ply_big_limbs(a)
        y = ply_big_limbs(b)
        n = UBound(x)
        m = UBound(y)
        If n = 0 Or m = 0 Then
          ply_big_mul = 0
          Exit Function
        End If
        ReDim r(n + m)
        s = 0.0
        For k = 2 To n + m
          lo = k - m
          If lo < 1 Then lo = 1
          hi = k - 1
          If hi > n Then hi = n
          c = 0.0
          Do
            last = lo + 15
            If last > hi Then last = hi
            For i = lo To last
              s = s + CDbl(x(i)) * y(k - i)
            Next
            t = Int(s / 16777216.0)
            s = s - t * 16777216.0
            c = c + t
            lo = last + 1
          Loop While lo <= hi
          r(k - 1) = s
          s = c
        Next
        r(n + m) = s
        ply_big_mul = ply_big_norm(r, x(0) * y(0))
      End Function
      """,
    [DivideMagnitudes] = """
      Function ply_big_udiv(ByRef a, ByRef b, ByVal remainder)
        Dim n, m, i, j, q, r, u, v, t, c, f, g, h, k, v1, v2
        n = UBound(b)
        If n = 0 Then Err.Raise vbObjectError + 1001, "DivideByZeroException", "Attempted to divide by zero."
        If ply_big_ucmp(a, b) < 0 Then
          If remainder Then
            r = a
            ply_big_udiv = ply_big_norm(r, a(0))
          Else
            ply_big_udiv = 0
          End If
          Exit Function
        End If
        m = UBound(a)
        If n = 1 Then
          h = CDbl(b(1))
          r = 0.0
          ReDim q(m)
          For i = m To 1 Step -1
            t = r * 16777216.0 + a(i)
            q(i) = Int(t / h)
            r = t - q(i) * h
          Next
          If remainder Then ply_big_udiv = a(0) * r + 0.0 Else ply_big_udiv = ply_big_norm(q, a(0) * b(0))
          Exit Function
        End If
        f = 1.0
        Do While b(n) * f < 8388608.0
          f = f * 2.0
        Loop
        ReDim u(m + 1)
        ReDim v(n)
        c = 0.0
        For i = 1 To m
          t = a(i) * f + c
          c = Int(t / 16777216.0)
          u(i) = t - c * 16777216.0
        Next
        u(m + 1) = c
        c = 0.0
        For i = 1 To n
          t = b(i) * f + c
          c = Int(t / 16777216.0)
          v(i) = t - c * 16777216.0
        Next
        v1 = v(n)
        v2 = v(n - 1)
        ReDim q(m - n + 1)
        For j = m - n + 1 To 1 Step -1
          t = u(j + n) * 16777216.0 + u(j + n - 1)
          g = Int(t / v1)
          h = t - g * v1
          Do While g >= 16777216.0 Or g * v2 > h * 16777216.0 + u(j + n - 2)
            g = g - 1
            h = h + v1
            If h >= 16777216.0 Then Exit Do
          Loop
          c = 0.0
          For i = 1 To n
            k = j + i - 1
            t = u(k) - g * v(i) + c
            c = Int(t / 16777216.0)
            u(k) = t - c * 16777216.0
          Next
          If u(j + n) + c < 0 Then
            g = g - 1
            c = 0
            For i = 1 To n
              k = j + i - 1
              t = u(k) + v(i) + c
              c = 0
              If t >= 16777216.0 Then
                t = t - 16777216.0
                c = 1
              End If
              u(k) = t
            Next
          End If
          u(j + n) = 0
          q(j) = g
        Next
        If Not remainder Then
          ply_big_udiv = ply_big_norm(q, a(0) * b(0))
          Exit Function
        End If
        ReDim r(n)
        c = 0.0
        For i = n To 1 Step -1
          t = c * 16777216.0 + u(i)
          r(i) = Int(t / f)
          c = t - r(i) * f
        Next
        ply_big_udiv = ply_big_norm(r, a(0))
      End Function
      """,
    [Divide] = """
      Function ply_big_div(ByRef a, ByRef b)
        Dim q, x, y
        If Not IsArray(a) Then
          If Not IsArray(b) Then
            If b = 0 Then Err.Raise vbObjectError + 1001, "DivideByZeroException", "Attempted to divide by zero."
            x = Abs(CDbl(a))
            y = Abs(CDbl(b))
            q = Int(x / y)
            If q * y > x Then q = q - 1
            If (a < 0) <> (b < 0) Then q = 0.0 - q
            ply_big_div = q
            Exit Function
          End If
        End If
        x = ply_big_limbs(a)
        y = ply_big_limbs(b)
        ply_big_div = ply_big_udiv(x, y, False)
      End Function
      """,
    [Remainder] = """
      Function ply_big_rem(ByRef a, ByRef b)
        Dim q, x, y
        If Not IsArray(a) Then
          If Not IsArray(b) Then
            If b = 0 Then Err.Raise vbObjectError + 1001, "DivideByZeroException", "Attempted to divide by zero."
            x = Abs(CDbl(a))
            y = Abs(CDbl(b))
            q = Int(x / y)
            If q * y > x Then q = q - 1
            x = x - q * y
            If a < 0 Then x = 0.0 - x
            ply_big_rem = x
            Exit Function
          End If
        End If
        x = ply_big_limbs(a)
        y = ply_big_limbs(b)
        ply_big_rem = ply_big_udiv(x, y, True)
      End Function
      """,
    [TwosComplement] = """
      Function ply_big_twos(ByRef x, ByVal n)
        Dim v, r, i, m, c, t
        v = ply_big_limbs(x)
        m = UBound(v)
        ReDim r(n)
        c = 1
        For i = 1 To n
          t = 0
          If i <= m Then t = v(i)
          If v(0) < 0 Then
            t = 16777215 - t + c
            c = 0
            If t = 16777216 Then
              t = 0
              c = 1
            End If
          End If
          r(i) = CLng(t)
        Next
        ply_big_twos = r
      End Function
      """,
    [FromTwosComplement] = """
      Function ply_big_signed(ByRef r)
        Dim i, c, t
        If r(UBound(r)) < 8388608 Then
          ply_big_signed = ply_big_norm(r, 1)
          Exit Function
        End If
        c = 1
        For i = 1 To UBound(r)
          t = 16777215 - r(i) + c
          c = 0
          If t = 16777216 Then
            t = 0
            c = 1
          End If
          r(i) = t
        Next
        ply_big_signed = ply_big_norm(r, -1)
      End Function
      """,
    [And] = Bitwise(And, "And", """
        If x(0) > 0 And y(0) > 0 Then
          n = UBound(x)
          If n > UBound(y) Then n = UBound(y)
          ReDim r(n)
          For i = 1 To n
            r(i) = x(i) And y(i)
          Next
          ply_big_and = ply_big_norm(r, 1)
          Exit Function
        End If

      """),
    [Or] = Bitwise(Or, "Or", ""),
    [Xor] = Bitwise(Xor, "Xor", ""),
    [ShiftLeft] = """
      Function ply_big_shl(ByRef x, ByVal n)
        Dim v, r, i, w, f, c, t
        If n < 0 Then
          ply_big_shl = ply_big_shr(x, -CDbl(n))
          Exit Function
        End If
        If Not IsArray(x) Then
          If x = 0 Then
            ply_big_shl = 0
            Exit Function
          End If
          If n < 53 Then
            t = x * 2.0 ^ n
            If Abs(t) <= 9007199254740991.0 Then
              ply_big_shl = t
              Exit Function
            End If
          End If
        End If
        v = ply_big_limbs(x)
        w = Int(n / 24)
        f = 2.0 ^ (n - w * 24)
        ReDim r(UBound(v) + w + 1)
        For i = 1 To w
          r(i) = 0
        Next
        c = 0.0
        For i = 1 To UBound(v)
          t = v(i) * f + c
          c = Int(t / 16777216.0)
          r(i + w) = t - c * 16777216.0
        Next
        r(UBound(r)) = c
        ply_big_shl = ply_big_norm(r, v(0))
      End Function
      """,
    [ShiftRight] = """
      Function ply_big_shr(ByRef x, ByVal n)
        Dim r, i, m, w, f, c, t, lost
        If n < 0 Then
          ply_big_shr = ply_big_shl(x, -CDbl(n))
          Exit Function
        End If
        If Not IsArray(x) Then
          If n < 54 Then
            ply_big_shr = Int(x / 2.0 ^ n)
          ElseIf x < 0 Then
            ply_big_shr = -1
          Else
            ply_big_shr = 0
          End If
          Exit Function
        End If
        w = Int(n / 24)
        m = UBound(x) - w
        If m < 1 Then
          If x(0) < 0 Then ply_big_shr = -1 Else ply_big_shr = 0
          Exit Function
        End If
        f = 2.0 ^ (n - w * 24)
        ReDim r(m + 1)
        c = 0.0
        For i = m To 1 Step -1
          t = c * 16777216.0 + x(i + w)
          r(i) = Int(t / f)
          c = t - r(i) * f
        Next
        r(m + 1) = 0
        If x(0) < 0 Then
          lost = (c <> 0)
          For i = 1 To w
            If lost Then Exit For
            lost = (x(i) <> 0)
          Next
          i = 1
          Do While lost
            r(i) = r(i) + 1
            lost = (r(i) = 16777216.0)
            If lost Then r(i) = 0
            i = i + 1
          Loop
        End If
        ply_big_shr = ply_big_norm(r, x(0))
      End Function
      """,
    [Low] = """
      Function ply_big_low(ByRef x)
        If IsArray(x) Then ply_big_low = x(0) * (x(2) * 16777216.0 + x(1)) Else ply_big_low = x
      End Function
      """,
    [Fit] = """
      Function ply_big_fit(ByRef x)
        If IsArray(x) Then Err.Raise vbObjectError + 1002, "OverflowException", "Arithmetic operation resulted in an overflow."
        ply_big_fit = x
      End Function
      """,
    [Fit64] = """
      Function ply_big_fit64(ByRef x, ByVal signed)
        Dim v
        If signed Then v = ply_i64(x) Else v = ply_u64(x)
        If ply_big_cmp(v, x) <> 0 Then Err.Raise vbObjectError + 1002, "OverflowException", "Arithmetic operation resulted in an overflow."
        ply_big_fit64 = v
      End Function
      """,
    [Remainder64] = """
      Function ply_big_rem64(ByRef a, ByRef b)
        If IsArray(a) And Not IsArray(b) Then
          If b = -1 Then
            If a(0) < 0 And a(1) = 0 And a(2) = 0 And a(3) = 32768 Then Err.Raise vbObjectError + 1002, "OverflowException", "Arithmetic operation resulted in an overflow."
          End If
        End If
        ply_big_rem64 = ply_big_rem(a, b)
      End Function
      """,
    [FromFloat] = """
      Function ply_big_f2l(ByVal x, ByVal signed, ByVal trap)
        Dim v, w
        v = ply_big_of(x)
        If signed Then w = ply_i64(v) Else w = ply_u64(v)
        If ply_big_cmp(v, w) <> 0 Then
          If trap Then Err.Raise vbObjectError + 1002, "OverflowException", "Arithmetic operation resulted in an overflow."
          If signed Then
            If x < 0 Then w = Array(-1, 0, 0, 32768) Else w = Array(1, 16777215, 16777215, 32767)
          Else
            If x < 0 Then w = 0 Else w = Array(1, 16777215, 16777215, 65535)
          End If
        End If
        ply_big_f2l = w
      End Function
      """,
    [Rotate64] = """
      Function ply_big_rotl64(ByRef x, ByVal n, ByVal signed)
        Dim hi, lo, h, l, f, g
        If n < 32 Then
          hi = ply_hi32(x)
          lo = ply_lo32(x)
        Else
          hi = ply_lo32(x)
          lo = ply_hi32(x)
          n = n - 32
        End If
        f = 2.0 ^ n
        g = 2.0 ^ (32 - n)
        h = Int(hi / g)
        l = Int(lo / g)
        ply_big_rotl64 = ply_join64((hi - h * g) * f + l, (lo - l * g) * f + h, signed)
      End Function
      """,
    [Absolute] = """
      Function ply_big_abs(ByRef x)
        If ply_big_cmp(x, 0) < 0 Then ply_big_abs = ply_big_neg(x) Else ply_big_abs = x
      End Function
      """,
    [Least] = """
      Function ply_big_min(ByRef a, ByRef b)
        If ply_big_cmp(a, b) < 0 Then ply_big_min = a Else ply_big_min = b
      End Function
      """,
    [Greatest] = """
      Function ply_big_max(ByRef a, ByRef b)
        If ply_big_cmp(a, b) > 0 Then ply_big_max = a Else ply_big_max = b
      End Function
      """,
    [Text] = """
      Function ply_big_text(ByRef x, ByVal radix)
        Dim v, i, n, k, p, c, t, s
        v = ply_big_limbs(x)
        n = UBound(v)
        If n = 0 Then
          ply_big_text = "0"
          Exit Function
        End If
        p = radix
        k = 1
        Do While p * radix <= 16777216
          p = p * radix
          k = k + 1
        Loop
        Do While n > 0
          c = 0.0
          For i = n To 1 Step -1
            t = c * 16777216.0 + v(i)
            v(i) = Int(t / p)
            c = t - v(i) * p
          Next
          If v(n) = 0 Then n = n - 1
          For i = 1 To k
            t = Int(c / radix)
            s = Mid("0123456789abcdefghijklmnopqrstuvwxyz", c - t * radix + 1, 1) & s
            c = t
            If n = 0 And c = 0 Then Exit For
          Next
        Loop
        If v(0) < 0 Then s = "-" & s
        ply_big_text = s
      End Function
      """,
    [PaddedText] = """
      Function ply_big_pad(ByRef x, ByVal radix, ByVal minDigits, ByVal upper)
        Dim s, sign
        s = ply_big_text(x, radix)
        If Left(s, 1) = "-" Then
          sign = "-"
          s = Mid(s, 2)
        End If
        If upper Then s = UCase(s)
        If Len(s) < minDigits Then s = String(minDigits - Len(s), "0") & s
        ply_big_pad = sign & s
      End Function
      """,
    [ArrayEquals] = """
      Function ply_big_arr_eq(ByRef a, ByRef b)
        Dim i
        ply_big_arr_eq = False
        If IsNull(a) Or IsNull(b) Then
          ply_big_arr_eq = (IsNull(a) And IsNull(b))
          Exit Function
        End If
        If UBound(a) <> UBound(b) Then Exit Function
        For i = 0 To UBound(a)
          If ply_big_cmp(a(i), b(i)) <> 0 Then Exit Function
        Next
        ply_big_arr_eq = True
      End Function
      """,
    [IndexOf] = """
      Function ply_big_index(ByVal list, ByRef x)
        Dim i
        ply_big_index = -1
        For i = 0 To list.Count - 1
          If ply_big_cmp(list.GetAt(i), x) = 0 Then
            ply_big_index = i
            Exit Function
          End If
        Next
      End Function
      """,
    [ToDouble] = """
      Function ply_big_dbl(ByRef x)
        Dim n, i, l
        If Not IsArray(x) Then
          ply_big_dbl = CDbl(x)
          Exit Function
        End If
        n = UBound(x)
        If n = 3 Then
          ply_big_dbl = x(0) * ((x(3) * 16777216.0 + x(2)) * 16777216.0 + x(1))
          Exit Function
        End If
        l = x(n - 2) * 16777216.0 + x(n - 3)
        If x(n - 3) / 2 = Int(x(n - 3) / 2) Then
          For i = 1 To n - 4
            If x(i) <> 0 Then
              l = l + 1
              Exit For
            End If
          Next
        End If
        ply_big_dbl = x(0) * ((x(n) * 16777216.0 + x(n - 1)) * 281474976710656.0 + l) * 2.0 ^ (24 * (n - 4))
      End Function
      """,
    [Of] = """
      Function ply_big_of(ByVal x)
        Dim r, i, s, h
        x = Fix(CDbl(x)) + 0.0
        If Abs(x) <= 9007199254740991.0 Then
          ply_big_of = x
          Exit Function
        End If
        s = Sgn(x)
        x = Abs(x)
        ReDim r(43)
        i = 0
        Do While x > 0
          i = i + 1
          h = Int(x / 16777216.0)
          r(i) = x - h * 16777216.0
          x = h
        Loop
        ReDim Preserve r(i)
        ply_big_of = ply_big_norm(r, s)
      End Function
      """
  };

  /// <summary>
  /// A bitwise operator: two numbers from 0 on by the operator of <c>Long</c> on their halves,
  /// everything else on the limbs of the two's complement, one limb longer than the longer operand.
  /// </summary>
  /// <param name="name">The helper's name.</param>
  /// <param name="operator">VBScript's operator.</param>
  /// <param name="shortcut">The statements for operands <c>x</c> and <c>y</c> in limbs that need no two's complement.</param>
  private static string Bitwise(string name, string @operator, string shortcut) => $"""
    Function {name}(ByRef a, ByRef b)
      Dim r, x, y, i, n, h, k
      If Not IsArray(a) Then
        If Not IsArray(b) Then
          If a >= 0 And b >= 0 Then
            h = Int(a / 16777216.0)
            k = Int(b / 16777216.0)
            {name} = (h {@operator} k) * 16777216.0 + ((a - h * 16777216.0) {@operator} (b - k * 16777216.0))
            Exit Function
          End If
        End If
      End If
      x = ply_big_limbs(a)
      y = ply_big_limbs(b)
    {shortcut}  n = UBound(x)
      If n < UBound(y) Then n = UBound(y)
      x = ply_big_twos(x, n + 1)
      y = ply_big_twos(y, n + 1)
      ReDim r(n + 1)
      For i = 1 To n + 1
        r(i) = x(i) {@operator} y(i)
      Next
      {name} = ply_big_signed(r)
    End Function
    """;

}
