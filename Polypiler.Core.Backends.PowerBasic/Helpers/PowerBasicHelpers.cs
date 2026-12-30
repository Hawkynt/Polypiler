using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.PowerBasic.Syntax;

namespace Polypiler.Core.Backends.PowerBasic;

/// <summary>
/// The helpers that stay with the PowerBASIC backend: each is an operation of the IR written with what
/// PowerBASIC 3.5 has, where its own operator computes something else. PowerBASIC evaluates integer
/// arithmetic on the x87 wherever the result might leave the type, keeps the exact value in a
/// comparison, and stores an out-of-range value into a <c>LONG</c> as the x87's indefinite integer; a
/// store into a <c>DWORD</c>, by contrast, takes the low 32 bits of any exact value below 2^63. So a
/// wrapping result is the exact value passed as an <c>EXT</c>, stored into a <c>DWORD</c> and
/// reinterpreted; a product of 32 bits is formed from 16-bit halves, because the x87 cannot hold the
/// exact product of two values above 2^31.5 in 64 bits; <c>SHIFT RIGHT</c> moves zeros into a
/// <c>LONG</c>, so the arithmetic shift is a helper. Each is read into the syntax tree once and
/// declared in a module only when the module names it.
/// </summary>
internal static class PowerBasicHelpers {

  /// <summary>The folder of the helpers in the repository, which their origin names.</summary>
  public const string Folder = "Polypiler.Core.Backends.PowerBasic/Helpers";

  /// <summary>A reference that names an object, as it is; error 91 for <c>null</c> (#2546).</summary>
  public const string Reference = "PlyRef&";

  /// <summary>An exact value reduced modulo 2^32 to an <c>i32</c>.</summary>
  public const string Wrap32 = "PlyWrap32&";

  /// <summary>An exact value reduced modulo 2^32 to a <c>u32</c>.</summary>
  public const string WrapU32 = "PlyWrapU32???";

  /// <summary>An exact value reduced modulo 2^16 to an <c>i16</c>.</summary>
  public const string Wrap16 = "PlyWrap16%";

  /// <summary>An exact value reduced modulo 2^16 to a <c>u16</c>.</summary>
  public const string WrapU16 = "PlyWrapU16??";

  /// <summary>An exact value reduced modulo 2^8 to an <c>i8</c>, held in an <c>INTEGER</c>.</summary>
  public const string Wrap8 = "PlyWrap8%";

  /// <summary>An exact value reduced modulo 2^8 to a <c>u8</c>.</summary>
  public const string WrapU8 = "PlyWrapU8?";

  /// <summary>An exact value as an <c>i32</c>; error 6 outside it.</summary>
  public const string Check32 = "PlyChk32&";

  /// <summary>An exact value as a <c>u32</c>; error 6 outside it.</summary>
  public const string CheckU32 = "PlyChkU32???";

  /// <summary>An exact value as an <c>i16</c>; error 6 outside it.</summary>
  public const string Check16 = "PlyChk16%";

  /// <summary>An exact value as a <c>u16</c>; error 6 outside it.</summary>
  public const string CheckU16 = "PlyChkU16??";

  /// <summary>An exact value as an <c>i8</c>; error 6 outside it.</summary>
  public const string Check8 = "PlyChk8%";

  /// <summary>An exact value as a <c>u8</c>; error 6 outside it.</summary>
  public const string CheckU8 = "PlyChkU8?";

  /// <summary>The product of two <c>u32</c> modulo 2^32, from 16-bit halves.</summary>
  public const string MultiplyU32 = "PlyMulU32???";

  /// <summary>The product of two <c>i32</c> modulo 2^32.</summary>
  public const string Multiply32 = "PlyMul32&";

  /// <summary>The quotient of two <c>i32</c>; error 6 for the smallest value divided by -1, error 11 for a zero divisor.</summary>
  public const string Divide32 = "PlyDiv32&";

  /// <summary>The remainder of two <c>i32</c>; error 6 for the smallest value and -1, error 11 for a zero divisor.</summary>
  public const string Remainder32 = "PlyRem32&";

  /// <summary>The arithmetic shift right of an <c>i32</c> by a count of 0 to 31.</summary>
  public const string ShiftRight32 = "PlySar32&";

  /// <summary>A float truncated toward zero and clamped to a range; a NaN 0.</summary>
  public const string Saturate = "PlySat#";

  /// <summary>A float truncated toward zero; error 6 outside a range or for a NaN.</summary>
  public const string CheckFloat = "PlyChkF#";

  /// <summary>The code unit of a string at an index; error 9 outside it.</summary>
  public const string CodeUnitAt = "PlyCharAt??";

  /// <summary>A part of a string by start and length; error 5 outside it.</summary>
  public const string Substring = "PlySubstring$";

  /// <summary>The first position of a needle at or after a start, or -1; error 5 for a start outside the string.</summary>
  public const string IndexOf = "PlyIndexOf&";

  /// <summary>Whether a text has at least so many units and every one of them is in a set (#3742): the test of <c>^c*$</c>, <c>^c+$</c> and <c>^c{n,}$</c>.</summary>
  public const string AllIn = "PlyAllIn%";

  /// <summary>Whether a unit of a set is anywhere in a text (#3742): the test of <c>c</c> and <c>c+</c>.</summary>
  public const string AnyIn = "PlyAnyIn%";

  /// <summary>The digits <c>parseInt</c> of ECMA-262 reads (#3742), a character for the value of each: after white space, a sign and a <c>0x</c> prefix the longest run of digits of the radix, which it gives back as 10 or 16 for none; the empty string for no digit or a radix outside 2 to 36.</summary>
  public const string ParseDigits = "PlyDigits$";

  /// <summary>
  /// ECMA-262's <c>parseInt</c> (#3742) without a radix or with 2, 4, 8, 10, 16 or 32: the nearest <c>DOUBLE</c>, rounded once.
  /// The first 56 bits or more are exact in an <c>EXT</c>, whose last bit then holds whether anything follows; the digits of a long decimal are written as bytes first.
  /// NaN without a digit.
  /// </summary>
  public const string ParseInt = "PlyParseInt#";

  /// <summary>ECMA-262's <c>parseInt</c> (#3742) with any radix: one <see cref="ParseInt"/> does not read is approximated as V8 does it, which ECMA-262 allows, in runs of digits whose multiplier stays within 32 bits, each step rounded to a <c>DOUBLE</c>.</summary>
  public const string ParseRadix = "PlyParseRadix#";

  /// <summary>The high 32 bits of a <c>QUAD</c> as a <c>DWORD</c>: the IR's <c>HighWord</c>.</summary>
  public const string High64 = "PlyHi???";

  /// <summary>The low 32 bits of a <c>QUAD</c> as a <c>DWORD</c>: the conversion of a 64-bit integer to <c>u32</c>.</summary>
  public const string Low64 = "PlyLo???";

  /// <summary>The <c>QUAD</c> of a high and a low <c>DWORD</c>: the IR's <c>JoinWords</c>.</summary>
  public const string Join64 = "PlyJoin&&";

  /// <summary>The <c>QUAD</c> of the bits of a <c>QWORD</c>: the IR's reinterpretation of a <c>u64</c> as an <c>i64</c>, where the dialect has the <c>QWORD</c>.</summary>
  public const string AsQuad = "PlyAsQuad&&";

  /// <summary>The <c>QWORD</c> of the bits of a <c>QUAD</c>: the IR's reinterpretation of an <c>i64</c> as a <c>u64</c>, where the dialect has the <c>QWORD</c>.</summary>
  public const string AsQword = "PlyAsQword";

  /// <summary>Whether a <c>DOUBLE</c> is a NaN, read from its bits: PowerBASIC compares a NaN as a number.</summary>
  public const string IsNaN = "PlyIsNaN%";

  /// <summary>Whether a float is below another as IEEE 754 has it: false if either is a NaN.</summary>
  public const string LessFloat = "PlyLtF%";

  /// <summary>Whether a float is at most another as IEEE 754 has it: false if either is a NaN.</summary>
  public const string LessOrEqualFloat = "PlyLeF%";

  /// <summary>Whether two floats are equal as IEEE 754 has it: false if either is a NaN.</summary>
  public const string EqualFloat = "PlyEqF%";

  /// <summary>Whether a <c>DOUBLE</c> is an infinity, read from its bits.</summary>
  public const string IsInfinity = "PlyIsInf%";

  /// <summary>Whether the sign bit of a <c>DOUBLE</c> is set, as it is for -0.</summary>
  public const string IsNegative = "PlyIsNeg%";

  /// <summary>The smaller of two floats as .NET's <c>Math.Min</c>: a NaN if either is one, -0 below +0.</summary>
  public const string MinFloat = "PlyMinF#";

  /// <summary>The larger of two floats as .NET's <c>Math.Max</c>: a NaN if either is one, +0 above -0.</summary>
  public const string MaxFloat = "PlyMaxF#";

  /// <summary>The sign of a float as -1, 0 or 1; the error of InvalidOperation for a NaN.</summary>
  public const string SignFloat = "PlySignF&";

  /// <summary>A float rounded to the nearest integer, a tie to the even one; NaN, infinities and the sign of a zero kept.</summary>
  public const string RoundEven = "PlyRoundEven#";

  /// <summary>A float rounded to the nearest integer, a tie away from zero.</summary>
  public const string RoundAway = "PlyRoundAway#";

  /// <summary>The remainder of a float division truncated toward zero, C's <c>fmod</c>, computed exactly.</summary>
  public const string RemainderFloat = "PlyFmod#";

  /// <summary>
  /// Whether an <c>EXT</c> lies exactly halfway between two <c>DOUBLE</c>s, and the other of them: where
  /// the x87's rounding to 64 bits lands on such a tie, the store rounds it to even and may leave the
  /// correctly rounded double one ulp away. A tie between the largest double and 2^1024 is found at half
  /// the value, and its finite side doubled back. The operations test the reflection
  /// <c>e + (e - d)</c> themselves and call this only when it is a double, so that the common case
  /// reads no bytes of a NaN or an infinity: that made each operation ten times slower.
  /// </summary>
  public const string HalfwayDouble = "PlyHalf%";

  /// <summary>
  /// The sign of <c>c - x*y</c>, exactly, where <c>c</c> less the x87's product is exact: Dekker's
  /// product of halves split at 2^32 + 1. Its <c>EXT</c>s, like those of <see cref="HalfwayDouble"/>,
  /// are passed by reference: pb36's x86-16 back end has no slot for an <c>EXT</c> passed by value, and
  /// a procedure it does not take keeps every shared dynamic array its callers use from it.
  /// </summary>
  public const string ResidualSign = "PlyRest%";

  /// <summary>Of a double and its neighbour across a tie, the one on the given side: above for 1, below for -1, the double itself for 0.</summary>
  public const string SideDouble = "PlySide#";

  /// <summary>The <c>DOUBLE</c> sum rounded once, as IEEE 754 has it, not twice as the x87 does: the error of Knuth's two-sum decides a tie.</summary>
  public const string AddDouble = "PlyAddD#";

  /// <summary>The <c>DOUBLE</c> difference rounded once, the sum of the negated subtrahend.</summary>
  public const string SubtractDouble = "PlySubD#";

  /// <summary>The <c>DOUBLE</c> product rounded once: the exact sign of the product less the x87's decides a tie.</summary>
  public const string MultiplyDouble = "PlyMulD#";

  /// <summary>The <c>DOUBLE</c> quotient rounded once: the exact sign of the dividend less the x87's quotient times the divisor decides a tie.</summary>
  public const string DivideDouble = "PlyDivD#";

  /// <summary>The bits of a <c>DOUBLE</c> as a <c>QUAD</c>.</summary>
  public const string DoubleBits = "PlyBitsD&&";

  /// <summary>The <c>DOUBLE</c> of the bits of a <c>QUAD</c>.</summary>
  public const string BitsDouble = "PlyFromBits#";

  /// <summary>ECMA-262's <c>ToUint32</c>: a <c>DOUBLE</c> without its fraction, modulo 2^32; a NaN and the infinities give 0.</summary>
  public const string ToUint32 = "PlyToU32???";

  /// <summary>ECMA-262's <c>ToInt32</c>: <see cref="ToUint32"/> read as a two's complement number.</summary>
  public const string ToInt32 = "PlyToI32&";

  /// <summary>A string that is not the text <c>null</c> is: the string, or error 91.</summary>
  public const string NotNullText = "PlyNotNull$";

  /// <summary>The host's random number in [0, 1), <c>RND</c> after one <c>RANDOMIZE TIMER</c> (#2587).</summary>
  public const string Random = "PlyRandom#";

  /// <summary>The host's monotonic clock in nanoseconds: <c>TIMER</c>, a day further at each midnight it passed (#2587).</summary>
  public const string MonotonicClock = "PlyMonotonic&&";

  /// <summary>The host's wall clock in nanoseconds since 1970: the days of <c>DATE$</c> and the seconds of <c>TIMER</c> (#2587).</summary>
  public const string WallClock = "PlyWallClock&&";

  /// <summary>
  /// ECMA-262's <c>Number::toString</c> of a <c>DOUBLE</c> (#2836): the shortest digits that read back as the
  /// number, the closest of them to it, in JavaScript's layout.
  /// </summary>
  public const string FormatDouble = "PlyFmtD$";

  /// <summary>Two to a power, or five to its negation for a negative one, in limbs of nine decimal digits: an exact expansion.</summary>
  public const string DecimalPower = "PlyDecPow$";

  /// <summary>The sum of two numbers in limbs.</summary>
  public const string DecimalAdd = "PlyDecAdd$";

  /// <summary>The decimal digits of a number in limbs times an integer below 10^18.</summary>
  public const string DecimalText = "PlyDecText$";

  /// <summary>A number in limbs of nine decimal digits, the lowest first, each a <c>LONG</c> of a string, times a factor up to 5^13.</summary>
  public const string DecimalMultiply = "PlyDecMul$";

  private const string Source = """
    FUNCTION PlyWrapU32???(BYVAL x AS EXT)
      LOCAL d AS DWORD
      d = x
      PlyWrapU32??? = d
    END FUNCTION

    FUNCTION PlyWrap32&(BYVAL x AS EXT)
      LOCAL d AS DWORD, r AS LONG
      d = x
      r = d
      PlyWrap32& = r
    END FUNCTION

    FUNCTION PlyWrapU16??(BYVAL x AS EXT)
      LOCAL d AS DWORD
      d = x
      PlyWrapU16?? = d AND &HFFFF&
    END FUNCTION

    FUNCTION PlyWrap16%(BYVAL x AS EXT)
      LOCAL d AS DWORD, r AS LONG
      d = x
      r = d AND &HFFFF&
      IF r >= 32768 THEN
        r = r - 65536
      END IF
      PlyWrap16% = r
    END FUNCTION

    FUNCTION PlyWrapU8?(BYVAL x AS EXT)
      LOCAL d AS DWORD
      d = x
      PlyWrapU8? = d AND 255
    END FUNCTION

    FUNCTION PlyWrap8%(BYVAL x AS EXT)
      LOCAL d AS DWORD, r AS LONG
      d = x
      r = d AND 255
      IF r >= 128 THEN
        r = r - 256
      END IF
      PlyWrap8% = r
    END FUNCTION

    FUNCTION PlyChk32&(BYVAL x AS EXT)
      IF x < -2147483648# OR x > 2147483647# THEN
        ERROR 6
      END IF
      PlyChk32& = x
    END FUNCTION

    FUNCTION PlyChkU32???(BYVAL x AS EXT)
      IF x < 0 OR x > 4294967295# THEN
        ERROR 6
      END IF
      PlyChkU32??? = x
    END FUNCTION

    FUNCTION PlyChk16%(BYVAL x AS EXT)
      IF x < -32768 OR x > 32767 THEN
        ERROR 6
      END IF
      PlyChk16% = x
    END FUNCTION

    FUNCTION PlyChkU16??(BYVAL x AS EXT)
      IF x < 0 OR x > 65535 THEN
        ERROR 6
      END IF
      PlyChkU16?? = x
    END FUNCTION

    FUNCTION PlyChk8%(BYVAL x AS EXT)
      IF x < -128 OR x > 127 THEN
        ERROR 6
      END IF
      PlyChk8% = x
    END FUNCTION

    FUNCTION PlyChkU8?(BYVAL x AS EXT)
      IF x < 0 OR x > 255 THEN
        ERROR 6
      END IF
      PlyChkU8? = x
    END FUNCTION

    FUNCTION PlyMulU32???(BYVAL a AS DWORD, BYVAL b AS DWORD)
      LOCAL al AS DWORD, ah AS DWORD, bl AS DWORD, bh AS DWORD, middle AS DWORD, r AS DWORD
      al = a AND &HFFFF&
      ah = a \ 65536
      bl = b AND &HFFFF&
      bh = b \ 65536
      middle = ah * bl + al * bh
      middle = middle AND &HFFFF&
      r = al * bl + middle * 65536
      PlyMulU32??? = r
    END FUNCTION

    FUNCTION PlyMul32&(BYVAL a AS LONG, BYVAL b AS LONG)
      LOCAL ua AS DWORD, ub AS DWORD, d AS DWORD, r AS LONG
      ua = a
      ub = b
      d = PlyMulU32???(ua, ub)
      r = d
      PlyMul32& = r
    END FUNCTION

    FUNCTION PlyDiv32&(BYVAL a AS LONG, BYVAL b AS LONG)
      IF b = -1 THEN
        IF a = &H80000000& THEN
          ERROR 6
        END IF
        PlyDiv32& = -a
      ELSE
        PlyDiv32& = a \ b
      END IF
    END FUNCTION

    FUNCTION PlyRem32&(BYVAL a AS LONG, BYVAL b AS LONG)
      IF b = -1 THEN
        IF a = &H80000000& THEN
          ERROR 6
        END IF
        PlyRem32& = 0
      ELSE
        PlyRem32& = a MOD b
      END IF
    END FUNCTION

    FUNCTION PlySar32&(BYVAL a AS LONG, BYVAL n AS LONG)
      IF a < 0 THEN
        a = NOT a
        SHIFT RIGHT a, n
        PlySar32& = NOT a
      ELSE
        SHIFT RIGHT a, n
        PlySar32& = a
      END IF
    END FUNCTION

    FUNCTION PlySat#(BYVAL x AS DOUBLE, BYVAL lowest AS DOUBLE, BYVAL highest AS DOUBLE)
      IF PlyIsNaN%(x) THEN
        PlySat# = 0
      ELSEIF x <= lowest THEN
        PlySat# = lowest
      ELSEIF x >= highest THEN
        PlySat# = highest
      ELSE
        PlySat# = FIX(x)
      END IF
    END FUNCTION

    FUNCTION PlyChkF#(BYVAL x AS DOUBLE, BYVAL lowest AS DOUBLE, BYVAL highest AS DOUBLE)
      LOCAL t AS DOUBLE
      IF PlyIsNaN%(x) THEN
        ERROR 6
      END IF
      t = FIX(x)
      IF t < lowest OR t > highest THEN
        ERROR 6
      END IF
      PlyChkF# = t
    END FUNCTION

    FUNCTION PlyCharAt??(s AS STRING, BYVAL i AS LONG)
      IF i < 0 OR i >= LEN(s) THEN
        ERROR 9
      END IF
      PlyCharAt?? = ASC(MID$(s, i + 1, 1))
    END FUNCTION

    FUNCTION PlySubstring$(s AS STRING, BYVAL start AS LONG, BYVAL length AS LONG)
      IF start < 0 OR length < 0 OR start > LEN(s) - length THEN
        ERROR 5
      END IF
      PlySubstring$ = MID$(s, start + 1, length)
    END FUNCTION

    FUNCTION PlyIndexOf&(s AS STRING, needle AS STRING, BYVAL start AS LONG)
      IF start < 0 OR start > LEN(s) THEN
        ERROR 5
      END IF
      IF LEN(needle) = 0 THEN
        PlyIndexOf& = start
      ELSE
        PlyIndexOf& = INSTR(start + 1, s, needle) - 1
      END IF
    END FUNCTION

    FUNCTION PlyAllIn%(s AS STRING, units AS STRING, BYVAL least AS LONG)
      LOCAL i AS LONG
      IF LEN(s) < least THEN
        EXIT FUNCTION
      END IF
      i = 1
      DO WHILE i <= LEN(s)
        IF INSTR(units, MID$(s, i, 1)) = 0 THEN
          EXIT FUNCTION
        END IF
        i = i + 1
      LOOP
      PlyAllIn% = -1
    END FUNCTION

    FUNCTION PlyAnyIn%(s AS STRING, units AS STRING)
      LOCAL i AS LONG
      i = 1
      DO WHILE i <= LEN(s)
        IF INSTR(units, MID$(s, i, 1)) <> 0 THEN
          PlyAnyIn% = -1
          EXIT FUNCTION
        END IF
        i = i + 1
      LOOP
    END FUNCTION

    FUNCTION PlyDigits$(s AS STRING, radix AS LONG, negative AS INTEGER)
      LOCAL i AS LONG, n AS LONG, c AS INTEGER, r AS STRING
      n = LEN(s)
      i = 1
      DO WHILE i <= n
        c = ASC(MID$(s, i, 1))
        IF NOT (c = 32 OR (c >= 9 AND c <= 13) OR c = 160) THEN
          EXIT DO
        END IF
        i = i + 1
      LOOP
      negative = 0
      IF i <= n THEN
        c = ASC(MID$(s, i, 1))
        IF c = 45 THEN
          negative = -1
          i = i + 1
        ELSEIF c = 43 THEN
          i = i + 1
        END IF
      END IF
      IF (radix = 0 OR radix = 16) AND i < n THEN
        IF MID$(s, i, 1) = "0" AND (MID$(s, i + 1, 1) = "x" OR MID$(s, i + 1, 1) = "X") THEN
          i = i + 2
          radix = 16
        END IF
      END IF
      IF radix = 0 THEN
        radix = 10
      END IF
      r = ""
      IF radix >= 2 AND radix <= 36 THEN
        DO WHILE i <= n
          c = ASC(MID$(s, i, 1))
          IF c >= 48 AND c <= 57 THEN
            c = c - 48
          ELSEIF c >= 97 AND c <= 122 THEN
            c = c - 87
          ELSEIF c >= 65 AND c <= 90 THEN
            c = c - 55
          ELSE
            c = 99
          END IF
          IF c >= radix THEN
            EXIT DO
          END IF
          r = r + CHR$(c)
          i = i + 1
        LOOP
      END IF
      PlyDigits$ = r
    END FUNCTION

    FUNCTION PlyParseInt#(s AS STRING, BYVAL radix AS LONG)
      LOCAL i AS LONG, j AS INTEGER, k AS LONG, c AS INTEGER, t AS INTEGER, negative AS INTEGER, v AS EXT, r AS DOUBLE, g AS STRING, w AS STRING
      g = PlyDigits$(s, radix, negative)
      IF LEN(g) = 0 THEN
        PlyParseInt# = CVD(CHR$(0, 0, 0, 0, 0, 0, 248, 255))
        EXIT FUNCTION
      END IF
      IF radix = 10 AND LEN(g) > 17 THEN
        w = ""
        i = 1
        DO WHILE i <= LEN(g) AND LEN(w) <= 128
          c = ASC(MID$(g, i, 1))
          j = LEN(w)
          DO WHILE j > 0
            t = ASC(MID$(w, j, 1)) * 10 + c
            c = t \ 256
            MID$(w, j, 1) = CHR$(t - c * 256)
            j = j - 1
          LOOP
          IF c > 0 THEN
            w = CHR$(c) + w
          END IF
          i = i + 1
        LOOP
        g = w
        radix = 256
      END IF
      v = 0
      k = 0
      i = 1
      DO WHILE i <= LEN(g)
        c = ASC(MID$(g, i, 1))
        IF v < 36028797018963968 THEN
          v = v * radix + c
        ELSE
          k = k + 1
          IF c <> 0 AND INT(v / 2) * 2 = v THEN
            v = v + 1
          END IF
        END IF
        i = i + 1
      LOOP
      r = v
      DO WHILE k > 0
        r = r * radix
        k = k - 1
      LOOP
      IF negative THEN
        r = -r
      END IF
      PlyParseInt# = r
    END FUNCTION

    FUNCTION PlyParseRadix#(s AS STRING, BYVAL radix AS LONG)
      LOCAL i AS LONG, c AS INTEGER, negative AS INTEGER, r AS DOUBLE, p AS LONG, m AS LONG, g AS STRING
      IF radix = 0 OR radix = 2 OR radix = 4 OR radix = 8 OR radix = 10 OR radix = 16 OR radix = 32 THEN
        PlyParseRadix# = PlyParseInt#(s, radix)
        EXIT FUNCTION
      END IF
      g = PlyDigits$(s, radix, negative)
      IF LEN(g) = 0 THEN
        PlyParseRadix# = CVD(CHR$(0, 0, 0, 0, 0, 0, 248, 255))
        EXIT FUNCTION
      END IF
      r = 0
      p = 0
      m = 1
      i = 1
      DO WHILE i <= LEN(g)
        c = ASC(MID$(g, i, 1))
        IF m > 1 OR r > 0 OR c > 0 THEN
          IF m * radix > 119304647 THEN
            r = PlyAddD#(PlyMulD#(r, m), p)
            p = 0
            m = 1
          END IF
          p = p * radix + c
          m = m * radix
        END IF
        i = i + 1
      LOOP
      r = PlyAddD#(PlyMulD#(r, m), p)
      IF negative THEN
        r = -r
      END IF
      PlyParseRadix# = r
    END FUNCTION
    """;

  /// <summary>
  /// The halves of a <c>QUAD</c> through an <c>EXT</c>, which holds every 64-bit integer exactly: the
  /// high half is the quotient by 2^32 rounded down, stored into a <c>DWORD</c>, which keeps the low 32
  /// bits of an exact value; the low half is the value so stored; a join adds the halves and takes 2^64
  /// off a value whose high half has its top bit set.
  /// </summary>
  private const string ExtendedSource = """
    FUNCTION PlyHi???(BYVAL q AS QUAD)
      LOCAL e AS EXT, d AS DWORD
      e = q
      d = INT(e / 4294967296##)
      PlyHi??? = d
    END FUNCTION

    FUNCTION PlyLo???(BYVAL q AS QUAD)
      LOCAL e AS EXT, d AS DWORD
      e = q
      d = e
      PlyLo??? = d
    END FUNCTION

    FUNCTION PlyJoin&&(BYVAL h AS DWORD, BYVAL l AS DWORD)
      LOCAL e AS EXT, q AS QUAD
      e = h * 4294967296## + l
      IF h > 2147483647 THEN
        e = e - 4294967296## * 4294967296##
      END IF
      q = e
      PlyJoin&& = q
    END FUNCTION
    """;

  /// <summary>
  /// The bits of one 64-bit type as the other, for the dialect with the <c>QWORD</c>. An assignment
  /// between the two converts the value, which a value outside the target's range does not survive,
  /// so a value past it is moved by 2^63 twice, each step within both ranges: a <c>QWORD</c> above
  /// the largest <c>QUAD</c> loses 2^63 as a <c>QWORD</c> and again as a <c>QUAD</c>, a negative
  /// <c>QUAD</c> gains it as a <c>QUAD</c> and again as a <c>QWORD</c>.
  /// </summary>
  private const string QwordSource = """
    FUNCTION PlyAsQuad&&(BYVAL q AS QWORD)
      LOCAL r AS QUAD
      IF q > 9223372036854775807 THEN
        r = q - 9223372036854775808
        r = r - 9223372036854775807&& - 1
      ELSE
        r = q
      END IF
      PlyAsQuad&& = r
    END FUNCTION

    FUNCTION PlyAsQword(BYVAL q AS QUAD) AS QWORD
      LOCAL r AS QWORD
      IF q < 0 THEN
        r = q + 9223372036854775807&& + 1
        r = r + 9223372036854775808
      ELSE
        r = q
      END IF
      PlyAsQword = r
    END FUNCTION
    """;

  // The host operations of Math.random, performance.now and Date.now (#2587), with what DOS has: RND,
  // seeded once from TIMER; TIMER, the seconds since midnight in steps of the timer tick (about 55 ms);
  // DATE$, mm-dd-yyyy. DOS keeps local time and knows no zone, so the wall clock is the local time
  // read as UTC. The monotonic clock adds a day each time TIMER went back past midnight between two
  // readings, which a program that reads it at least once a day never misses. The days since 1970 are
  // the proleptic Gregorian count of Howard Hinnant's days_from_civil, for a year from 1980 on.
  private const string HostSource = """
    FUNCTION PlyRandom#()
      STATIC seeded AS INTEGER
      IF seeded = 0 THEN
        RANDOMIZE TIMER
        seeded = -1
      END IF
      PlyRandom# = RND
    END FUNCTION

    FUNCTION PlyMonotonic&&()
      STATIC last AS EXT, days AS EXT
      LOCAL t AS EXT
      t = TIMER
      IF t < last THEN
        days = days + 1
      END IF
      last = t
      PlyMonotonic&& = (days * 86400 + t) * 1000000000
    END FUNCTION

    FUNCTION PlyWallClock&&()
      LOCAL d AS STRING, t AS EXT, y AS EXT, m AS EXT, days AS EXT
      d = DATE$
      t = TIMER
      IF DATE$ <> d THEN
        d = DATE$
        t = TIMER
      END IF
      y = VAL(MID$(d, 7, 4))
      m = VAL(MID$(d, 1, 2))
      IF m <= 2 THEN
        y = y - 1
        m = m + 9
      ELSE
        m = m - 3
      END IF
      days = y * 365 + FIX(y / 4) - FIX(y / 100) + FIX(y / 400) + FIX((153 * m + 2) / 5) + VAL(MID$(d, 4, 2)) - 719469
      PlyWallClock&& = (days * 86400 + t) * 1000000000
    END FUNCTION
    """;

  /// <summary>
  /// The floating-point helpers. A NaN, an infinity and a sign are read from the bytes <c>MKD$</c> gives,
  /// since PowerBASIC compares a NaN as a number. A rounding and a remainder
  /// compute in an <c>EXT</c>, which holds every <c>DOUBLE</c> exactly: the remainder subtracts the
  /// divisor scaled by powers of two from the largest down, each difference exact, as <c>fmod</c> does.
  /// </summary>
  private const string FloatSource = """
    FUNCTION PlyIsNaN%(BYVAL d AS DOUBLE)
      LOCAL s AS STRING, h AS DWORD, r AS INTEGER
      s = MKD$(d)
      h = CVDWD(MID$(s, 5, 4)) AND 2147483647
      r = 0
      IF h > 2146435072 THEN
        r = -1
      ELSEIF h = 2146435072 AND CVDWD(LEFT$(s, 4)) <> 0 THEN
        r = -1
      END IF
      PlyIsNaN% = r
    END FUNCTION

    FUNCTION PlyIsInf%(BYVAL d AS DOUBLE)
      LOCAL s AS STRING, h AS DWORD, r AS INTEGER
      s = MKD$(d)
      h = CVDWD(MID$(s, 5, 4)) AND 2147483647
      r = 0
      IF h = 2146435072 AND CVDWD(LEFT$(s, 4)) = 0 THEN
        r = -1
      END IF
      PlyIsInf% = r
    END FUNCTION

    FUNCTION PlyIsNeg%(BYVAL d AS DOUBLE)
      LOCAL r AS INTEGER
      r = 0
      IF ASC(MID$(MKD$(d), 8, 1)) >= 128 THEN
        r = -1
      END IF
      PlyIsNeg% = r
    END FUNCTION

    FUNCTION PlyLtF%(BYVAL a AS DOUBLE, BYVAL b AS DOUBLE)
      LOCAL r AS INTEGER
      r = 0
      IF PlyIsNaN%(a) OR PlyIsNaN%(b) THEN
        r = 0
      ELSEIF a < b THEN
        r = -1
      END IF
      PlyLtF% = r
    END FUNCTION

    FUNCTION PlyLeF%(BYVAL a AS DOUBLE, BYVAL b AS DOUBLE)
      LOCAL r AS INTEGER
      r = 0
      IF PlyIsNaN%(a) OR PlyIsNaN%(b) THEN
        r = 0
      ELSEIF a <= b THEN
        r = -1
      END IF
      PlyLeF% = r
    END FUNCTION

    FUNCTION PlyEqF%(BYVAL a AS DOUBLE, BYVAL b AS DOUBLE)
      LOCAL r AS INTEGER
      r = 0
      IF PlyIsNaN%(a) OR PlyIsNaN%(b) THEN
        r = 0
      ELSEIF a = b THEN
        r = -1
      END IF
      PlyEqF% = r
    END FUNCTION

    FUNCTION PlyMinF#(BYVAL a AS DOUBLE, BYVAL b AS DOUBLE)
      LOCAL r AS DOUBLE
      IF PlyIsNaN%(a) THEN
        r = a
      ELSEIF PlyIsNaN%(b) THEN
        r = b
      ELSEIF a < b THEN
        r = a
      ELSEIF b < a THEN
        r = b
      ELSEIF PlyIsNeg%(a) THEN
        r = a
      ELSE
        r = b
      END IF
      PlyMinF# = r
    END FUNCTION

    FUNCTION PlyMaxF#(BYVAL a AS DOUBLE, BYVAL b AS DOUBLE)
      LOCAL r AS DOUBLE
      IF PlyIsNaN%(a) THEN
        r = a
      ELSEIF PlyIsNaN%(b) THEN
        r = b
      ELSEIF a > b THEN
        r = a
      ELSEIF b > a THEN
        r = b
      ELSEIF PlyIsNeg%(a) THEN
        r = b
      ELSE
        r = a
      END IF
      PlyMaxF# = r
    END FUNCTION

    FUNCTION PlySignF&(BYVAL d AS DOUBLE)
      LOCAL r AS LONG
      IF PlyIsNaN%(d) THEN
        ERROR 202
      END IF
      r = 0
      IF d > 0 THEN
        r = 1
      ELSEIF d < 0 THEN
        r = -1
      END IF
      PlySignF& = r
    END FUNCTION

    FUNCTION PlyRoundEven#(BYVAL d AS DOUBLE)
      LOCAL e AS EXT, f AS EXT, r AS DOUBLE
      r = d
      IF PlyIsNaN%(d) = 0 AND ABS(d) < 4503599627370496# THEN
        e = d
        f = INT(e)
        e = e - f
        IF e > 0.5 THEN
          f = f + 1
        ELSEIF e = 0.5 THEN
          IF INT(f / 2) * 2 <> f THEN
            f = f + 1
          END IF
        END IF
        IF f = 0 THEN
          r = d * 0
        ELSE
          r = f
        END IF
      END IF
      PlyRoundEven# = r
    END FUNCTION

    FUNCTION PlyRoundAway#(BYVAL d AS DOUBLE)
      LOCAL e AS EXT, f AS EXT, r AS DOUBLE
      r = d
      IF PlyIsNaN%(d) = 0 AND ABS(d) < 4503599627370496# THEN
        e = d
        f = INT(e)
        e = e - f
        IF e > 0.5 THEN
          f = f + 1
        ELSEIF e = 0.5 AND d > 0 THEN
          f = f + 1
        END IF
        IF f = 0 THEN
          r = d * 0
        ELSE
          r = f
        END IF
      END IF
      PlyRoundAway# = r
    END FUNCTION

    FUNCTION PlyFmod#(BYVAL a AS DOUBLE, BYVAL b AS DOUBLE)
      LOCAL r AS EXT, m AS EXT, t AS EXT, q AS DOUBLE
      IF PlyIsNaN%(a) THEN
        q = a
      ELSEIF PlyIsNaN%(b) THEN
        q = b
      ELSEIF b = 0 OR PlyIsInf%(a) THEN
        q = CVD(CHR$(0, 0, 0, 0, 0, 0, 248, 255))
      ELSEIF PlyIsInf%(b) OR a = 0 THEN
        q = a
      ELSE
        r = ABS(a)
        m = ABS(b)
        IF r >= m THEN
          t = m
          DO WHILE t * 2 <= r
            t = t * 2
          LOOP
          DO WHILE t >= m
            IF r >= t THEN
              r = r - t
            END IF
            t = t / 2
          LOOP
        END IF
        IF r = 0 THEN
          q = a * 0
        ELSEIF a < 0 THEN
          q = -r
        ELSE
          q = r
        END IF
      END IF
      PlyFmod# = q
    END FUNCTION

    FUNCTION PlyHalf%(v AS EXT, od AS DOUBLE)
      LOCAL e AS EXT, d AS DOUBLE, t AS EXT, o AS EXT, r AS INTEGER
      r = 0
      e = v
      d = e
      t = e - d
      IF t <> 0 THEN
        o = e + t
        od = o
        IF od = o THEN
          IF PlyIsInf%(d) THEN
            e = e / 2
            d = e
            t = e - d
            IF PlyIsInf%(d) = 0 AND t <> 0 THEN
              o = e + t
              od = o
              IF od = o THEN
                r = -1
                od = o * 2
              END IF
            END IF
          ELSEIF PlyIsNaN%(d) = 0 THEN
            r = -1
          END IF
        END IF
      END IF
      PlyHalf% = r
    END FUNCTION

    FUNCTION PlyRest%(c AS EXT, x AS EXT, y AS EXT)
      LOCAL p AS EXT, g AS EXT, xh AS EXT, xl AS EXT, yh AS EXT, yl AS EXT, r AS EXT
      p = x * y
      g = 4294967297 * x
      xh = g - (g - x)
      xl = x - xh
      g = 4294967297 * y
      yh = g - (g - y)
      yl = y - yh
      r = (c - p) - ((((xh * yh - p) + xh * yl) + xl * yh) + xl * yl)
      PlyRest% = SGN(r)
    END FUNCTION

    FUNCTION PlySide#(BYVAL d AS DOUBLE, BYVAL od AS DOUBLE, BYVAL side AS INTEGER)
      LOCAL r AS DOUBLE
      r = d
      IF side > 0 AND od > d THEN
        r = od
      ELSEIF side < 0 AND od < d THEN
        r = od
      END IF
      PlySide# = r
    END FUNCTION

    FUNCTION PlyAddD#(BYVAL a AS DOUBLE, BYVAL b AS DOUBLE)
      LOCAL x AS EXT, y AS EXT, e AS EXT, t AS EXT, o AS EXT, d AS DOUBLE, od AS DOUBLE, v AS EXT
      x = a
      y = b
      e = x + y
      d = e
      t = e - d
      o = e + t
      od = o
      IF t <> 0 AND od = o THEN
        IF PlyHalf%(e, od) THEN
          v = e - x
          d = PlySide#(d, od, SGN((x - (e - v)) + (y - v)))
        END IF
      END IF
      PlyAddD# = d
    END FUNCTION

    FUNCTION PlySubD#(BYVAL a AS DOUBLE, BYVAL b AS DOUBLE)
      PlySubD# = PlyAddD#(a, -b)
    END FUNCTION

    FUNCTION PlyMulD#(BYVAL a AS DOUBLE, BYVAL b AS DOUBLE)
      LOCAL x AS EXT, y AS EXT, e AS EXT, t AS EXT, o AS EXT, d AS DOUBLE, od AS DOUBLE
      x = a
      y = b
      e = x * y
      d = e
      t = e - d
      o = e + t
      od = o
      IF t <> 0 AND od = o THEN
        IF PlyHalf%(e, od) THEN
          d = PlySide#(d, od, -PlyRest%(e, x, y))
        END IF
      END IF
      PlyMulD# = d
    END FUNCTION

    FUNCTION PlyDivD#(BYVAL a AS DOUBLE, BYVAL b AS DOUBLE)
      LOCAL x AS EXT, y AS EXT, e AS EXT, t AS EXT, o AS EXT, d AS DOUBLE, od AS DOUBLE
      x = a
      y = b
      e = x / y
      d = e
      t = e - d
      o = e + t
      od = o
      IF t <> 0 AND od = o THEN
        IF PlyHalf%(e, od) THEN
          d = PlySide#(d, od, PlyRest%(x, e, y) * SGN(b))
        END IF
      END IF
      PlyDivD# = d
    END FUNCTION

    FUNCTION PlyBitsD&&(BYVAL d AS DOUBLE)
      LOCAL s AS STRING
      s = MKD$(d)
      PlyBitsD&& = PlyJoin&&(CVDWD(MID$(s, 5, 4)), CVDWD(LEFT$(s, 4)))
    END FUNCTION

    FUNCTION PlyFromBits#(BYVAL q AS QUAD)
      PlyFromBits# = CVD(MKDWD$(PlyLo???(q)) + MKDWD$(PlyHi???(q)))
    END FUNCTION
    """;

  // The number is integral in an EXT, and so is its quotient by 2^32, a power of two: the remainder
  // t - INT(t / 2^32) * 2^32 is exact for every finite DOUBLE, 0 from 2^84 on, where 2^32 divides it.
  private const string WordSource = """
    FUNCTION PlyToU32???(BYVAL d AS DOUBLE)
      LOCAL t AS EXT, r AS DWORD
      r = 0
      IF PlyIsNaN%(d) = 0 AND PlyIsInf%(d) = 0 THEN
        t = d
        t = FIX(t)
        t = t - INT(t / 4294967296) * 4294967296
        r = t
      END IF
      PlyToU32??? = r
    END FUNCTION

    FUNCTION PlyToI32&(BYVAL d AS DOUBLE)
      LOCAL t AS EXT, r AS LONG
      t = PlyToU32???(d)
      IF t >= 2147483648 THEN
        t = t - 4294967296
      END IF
      r = t
      PlyToI32& = r
    END FUNCTION
    """;

  // The digits of ECMA-262 6.1.6.1.20 with the closest choice of its second note, as V8 and .NET print them.
  // A finite double is m * 2^e. The halfway points to its neighbours bound the numbers that read back as it,
  // both included when m is even, since a tie rounds to the even neighbour. Times 2 (or 4 where the
  // neighbour below lies closer, at a power of two), the bounds and the number are integers times 2^p,
  // expanded exactly as decimal digits: times 2^p for p >= 0, times 5^-p with -p places after the point
  // otherwise. The shortest decimal is the first prefix length at which a multiple of its unit lies inside
  // the bounds; of those, the one closest to the number, even on a tie.
  private const string TextSource = """
    FUNCTION PlyDecMul$(BYVAL a AS STRING, BYVAL f AS LONG)
      LOCAL i AS INTEGER, c AS QUAD, t AS QUAD, r AS STRING
      r = a
      c = 0
      i = 1
      DO WHILE i <= LEN(a)
        t = CVL(MID$(a, i, 4))
        t = t * f + c
        c = t \ 1000000000
        MID$(r, i, 4) = MKL$(t - c * 1000000000)
        i = i + 4
      LOOP
      DO WHILE c > 0
        t = c \ 1000000000
        r = r + MKL$(c - t * 1000000000)
        c = t
      LOOP
      PlyDecMul$ = r
    END FUNCTION

    FUNCTION PlyDecAdd$(BYVAL a AS STRING, BYVAL b AS STRING)
      LOCAL i AS INTEGER, c AS LONG, t AS LONG, r AS STRING
      IF LEN(a) < LEN(b) THEN
        r = a
        a = b
        b = r
      END IF
      r = a
      c = 0
      i = 1
      DO WHILE i <= LEN(a)
        t = CVL(MID$(a, i, 4)) + c
        IF i <= LEN(b) THEN
          t = t + CVL(MID$(b, i, 4))
        END IF
        c = 0
        IF t >= 1000000000 THEN
          t = t - 1000000000
          c = 1
        END IF
        MID$(r, i, 4) = MKL$(t)
        i = i + 4
      LOOP
      IF c > 0 THEN
        r = r + MKL$(c)
      END IF
      PlyDecAdd$ = r
    END FUNCTION

    FUNCTION PlyDecPow$(BYVAL p AS INTEGER)
      LOCAL r AS STRING, f AS LONG, b AS LONG, chunk AS LONG, steps AS INTEGER
      r = MKL$(1)
      b = 2
      chunk = 1073741824
      steps = 30
      IF p < 0 THEN
        p = -p
        b = 5
        chunk = 1220703125
        steps = 13
      END IF
      DO WHILE p >= steps
        r = PlyDecMul$(r, chunk)
        p = p - steps
      LOOP
      f = 1
      DO WHILE p > 0
        f = f * b
        p = p - 1
      LOOP
      IF f > 1 THEN
        r = PlyDecMul$(r, f)
      END IF
      PlyDecPow$ = r
    END FUNCTION

    FUNCTION PlyDecText$(BYVAL x AS STRING, BYVAL n AS QUAD)
      LOCAL r AS STRING, h AS QUAD, i AS INTEGER
      h = n \ 1000000000
      x = PlyDecAdd$(PlyDecMul$(x, n - h * 1000000000), MKL$(0) + PlyDecMul$(x, h))
      i = LEN(x) - 3
      DO WHILE i > 1 AND CVL(MID$(x, i, 4)) = 0
        i = i - 4
      LOOP
      r = LTRIM$(STR$(CVL(MID$(x, i, 4))))
      i = i - 4
      DO WHILE i >= 1
        r = r + RIGHT$(STR$(1000000000 + CVL(MID$(x, i, 4))), 9)
        i = i - 4
      LOOP
      PlyDecText$ = r
    END FUNCTION

    FUNCTION PlyFmtD$(BYVAL d AS DOUBLE)
      LOCAL s AS STRING, h AS DWORD, lo AS DWORD, e AS INTEGER, p AS INTEGER, m AS QUAD, f AS QUAD, sign AS STRING
      LOCAL lw AS STRING, vw AS STRING, hw AS STRING, w AS INTEGER, j AS INTEGER, k AS INTEGER, n AS INTEGER, z AS INTEGER
      LOCAL ll AS INTEGER, lv AS INTEGER, lh AS INTEGER, inside AS INTEGER, found AS INTEGER, t AS INTEGER
      LOCAL lp AS QUAD, vp AS QUAD, hp AS QUAD, c AS QUAD, top AS QUAD, sd AS QUAD, dg AS STRING, r AS STRING, x AS STRING
      s = MKD$(d)
      h = CVDWD(MID$(s, 5, 4))
      lo = CVDWD(LEFT$(s, 4))
      sign = ""
      IF h >= 2147483648 THEN
        sign = "-"
        h = h - 2147483648
      END IF
      IF h >= 2146435072 THEN
        IF h = 2146435072 AND lo = 0 THEN
          PlyFmtD$ = sign + "Infinity"
        ELSE
          PlyFmtD$ = "NaN"
        END IF
        EXIT FUNCTION
      END IF
      e = h \ 1048576
      m = h - e * 1048576
      m = m * 4294967296 + lo
      IF e = 0 AND m = 0 THEN
        PlyFmtD$ = "0"
        EXIT FUNCTION
      END IF
      IF e > 0 THEN
        m = m + 4503599627370496
        e = e - 1075
      ELSE
        e = -1074
      END IF
      IF e <= 0 AND e > -53 THEN
        f = 1
        t = e
        DO WHILE t < 0
          f = f * 2
          t = t + 1
        LOOP
        IF m MOD f = 0 THEN
          PlyFmtD$ = sign + LTRIM$(STR$(m \ f))
          EXIT FUNCTION
        END IF
      END IF
      inside = 0
      IF m MOD 2 = 0 THEN
        inside = -1
      END IF
      IF m = 4503599627370496 AND e > -1074 THEN
        p = e - 2
        x = PlyDecPow$(p)
        lw = PlyDecText$(x, 4 * m - 1)
        vw = PlyDecText$(x, 4 * m)
        hw = PlyDecText$(x, 4 * m + 2)
      ELSE
        p = e - 1
        x = PlyDecPow$(p)
        lw = PlyDecText$(x, 2 * m - 1)
        vw = PlyDecText$(x, 2 * m)
        hw = PlyDecText$(x, 2 * m + 1)
      END IF
      w = LEN(hw)
      lw = STRING$(w - LEN(lw), "0") + lw
      vw = STRING$(w - LEN(vw), "0") + vw
      ll = w
      DO WHILE ll > 0 AND MID$(lw, ll, 1) = "0"
        ll = ll - 1
      LOOP
      lv = w
      DO WHILE lv > 0 AND MID$(vw, lv, 1) = "0"
        lv = lv - 1
      LOOP
      lh = w
      DO WHILE lh > 0 AND MID$(hw, lh, 1) = "0"
        lh = lh - 1
      LOOP
      lp = 0
      vp = 0
      hp = 0
      found = 0
      j = 0
      DO WHILE found = 0
        j = j + 1
        lp = lp * 10 + ASC(MID$(lw, j, 1)) - 48
        vp = vp * 10 + ASC(MID$(vw, j, 1)) - 48
        hp = hp * 10 + ASC(MID$(hw, j, 1)) - 48
        c = lp
        IF ll > j OR inside = 0 THEN
          c = lp + 1
        END IF
        top = hp
        IF lh <= j AND inside = 0 THEN
          top = hp - 1
        END IF
        IF c <= top THEN
          found = -1
        END IF
      LOOP
      sd = vp
      t = 0
      IF j < w THEN
        t = ASC(MID$(vw, j + 1, 1)) - 48
      END IF
      IF t > 5 OR t = 5 AND lv > j + 1 OR t = 5 AND lv <= j + 1 AND vp MOD 2 = 1 THEN
        sd = vp + 1
      END IF
      IF sd < c THEN
        sd = c
      ELSEIF sd > top THEN
        sd = top
      END IF
      dg = LTRIM$(STR$(sd))
      z = 0
      DO WHILE RIGHT$(dg, 1) = "0"
        dg = LEFT$(dg, LEN(dg) - 1)
        z = z + 1
      LOOP
      k = LEN(dg)
      n = k + z + w - j
      IF p < 0 THEN
        n = n + p
      END IF
      IF k <= n AND n <= 21 THEN
        r = dg + STRING$(n - k, "0")
      ELSEIF 0 < n AND n <= 21 THEN
        r = LEFT$(dg, n) + "." + MID$(dg, n + 1)
      ELSEIF -6 < n AND n <= 0 THEN
        r = "0." + STRING$(-n, "0") + dg
      ELSE
        r = LEFT$(dg, 1)
        IF k > 1 THEN
          r = r + "." + MID$(dg, 2)
        END IF
        IF n - 1 < 0 THEN
          r = r + "e-" + LTRIM$(STR$(1 - n))
        ELSE
          r = r + "e+" + LTRIM$(STR$(n - 1))
        END IF
      END IF
      PlyFmtD$ = sign + r
    END FUNCTION
    """;

  private const string ObjectSource = """
    FUNCTION PlyRef&(BYVAL h AS LONG)
      IF h = 0 THEN
        ERROR 91
      END IF
      PlyRef& = h
    END FUNCTION

    FUNCTION PlyNotNull$(BYVAL s AS STRING)
      IF s = CHR$(0, 110, 117, 108, 108, 0) THEN
        ERROR 91
      END IF
      PlyNotNull$ = s
    END FUNCTION
    """;

  private static readonly Lazy<IReadOnlyDictionary<string, PbProcedure>> _declarations = new(() =>
    PbSyntaxReader.Procedures(Source + "\n\n" + ExtendedSource + "\n\n" + QwordSource + "\n\n" + FloatSource + "\n\n" + WordSource + "\n\n" + TextSource + "\n\n" + ObjectSource + "\n\n" + HostSource).ToDictionary(procedure => procedure.Name, procedure => procedure with { IsHelper = true }, StringComparer.Ordinal));

  /// <summary>Every helper, in the order a module declares them.</summary>
  public static IReadOnlyList<string> Order { get; } = [
    WrapU32, Wrap32, WrapU16, Wrap16, WrapU8, Wrap8, Check32, CheckU32, Check16, CheckU16, Check8, CheckU8,
    MultiplyU32, Multiply32, Divide32, Remainder32, ShiftRight32, Saturate, CheckFloat, CodeUnitAt, Substring, IndexOf, AllIn, AnyIn, ParseDigits, ParseInt, ParseRadix,
    High64, Low64, Join64, AsQuad, AsQword,
    IsNaN, IsInfinity, IsNegative, LessFloat, LessOrEqualFloat, EqualFloat, MinFloat, MaxFloat, SignFloat, RoundEven, RoundAway, RemainderFloat,
    HalfwayDouble, ResidualSign, SideDouble, AddDouble, SubtractDouble, MultiplyDouble, DivideDouble, DoubleBits, BitsDouble,
    ToUint32, ToInt32, DecimalMultiply, DecimalAdd, DecimalPower, DecimalText, FormatDouble,
    Reference, NotNullText, Random, MonotonicClock, WallClock
  ];

  /// <summary>The names of every helper without their suffixes, which no name of a module may take.</summary>
  public static IReadOnlyList<string> Names { get; } = [.. Order.Select(name => name.TrimEnd('?', '%', '&', '!', '#', '$'))];

  /// <summary>The declaration of a helper.</summary>
  /// <param name="name">The helper's name, one of <see cref="Order"/>.</param>
  /// <returns>Its procedure.</returns>
  public static PbProcedure Declaration(string name) => _declarations.Value[name];

  /// <summary>The helpers a helper calls.</summary>
  /// <param name="name">The helper's name.</param>
  /// <returns>Their names.</returns>
  public static IEnumerable<string> Needs(string name) => name switch {
    Multiply32 => [MultiplyU32],
    Saturate or CheckFloat or LessFloat or LessOrEqualFloat or EqualFloat => [IsNaN],
    MinFloat or MaxFloat => [IsNaN, IsNegative],
    SignFloat or RoundEven or RoundAway => [IsNaN],
    RemainderFloat or HalfwayDouble => [IsNaN, IsInfinity],
    AddDouble => [HalfwayDouble, SideDouble],
    SubtractDouble => [AddDouble],
    MultiplyDouble or DivideDouble => [HalfwayDouble, ResidualSign, SideDouble],
    ParseInt => [ParseDigits],
    ParseRadix => [ParseInt, ParseDigits, MultiplyDouble, AddDouble],
    DoubleBits => [Join64],
    BitsDouble => [High64, Low64],
    ToUint32 => [IsNaN, IsInfinity],
    ToInt32 => [ToUint32],
    DecimalPower => [DecimalMultiply],
    DecimalText => [DecimalMultiply, DecimalAdd],
    FormatDouble => [DecimalPower, DecimalText],
    _ => []
  };

}
