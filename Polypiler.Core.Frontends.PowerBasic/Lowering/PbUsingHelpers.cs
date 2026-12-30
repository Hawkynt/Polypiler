namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The helpers of <c>PRINT USING</c> and <c>USING$</c>, written in PowerBASIC as <see cref="PbHelpers"/>
/// are. <c>PlyUsingInit</c> takes the format; each value then writes the text of the format up to its
/// field, the field, and the text after it up to the next field, starting the format again when it is
/// used up; <c>PlyUsingEnd$</c> writes what is left before the next field. The format and the position in
/// it are the globals <c>PLYGUFMT$</c> and <c>PLYGUPOS&amp;</c>. Converted from FreeBASIC's runtime
/// (freebasic/fbc@03b4c6d6ee37be65d153d41e52b5888cbedbe0d3, src/rtlib/io_printusg.c, LGPL-2.1-or-later
/// with the static linking exception): the literal text with <c>_</c> escaping, the string fields
/// <c>!</c>, <c>&amp;</c> and <c>\ \</c>, and the numeric field of <c>#</c>, <c>.</c>, <c>,</c>,
/// <c>**</c>, <c>$$</c>, <c>**$</c>, a leading or trailing <c>+</c>, a trailing <c>-</c>, <c>^^^^</c> and
/// the <c>%</c> of a number too wide. A real in a field without an exponent is rounded as PB-Compiler
/// rounds it (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, Ir/IrLowering.cs
/// EmitUsingBody): the value times ten to the decimals, to the nearest integer, a tie to the even one;
/// otherwise its digits are those of Visual Basic's text of it, 15 of a <c>DOUBLE</c> and 7 of a
/// <c>SINGLE</c>.
/// </summary>
internal static class PbUsingHelpers {

  public const string Source = """
    ' PRINT USING's format, from its start
    SUB PlyUsingInit(BYVAL f AS STRING)
      PLYGUFMT$ = f
      PLYGUPOS& = 0
    END SUB

    ' The text after the last value, up to the next field
    FUNCTION PlyUsingEnd$()
      PlyUsingEnd$ = PlyUsingText$
    END FUNCTION

    ' The literal text of the format up to the next field; _ writes the character after it
    FUNCTION PlyUsingText$()
      DIM r AS STRING, c AS STRING, nc AS STRING, nnc AS STRING, n AS LONG
      n = LEN(PLYGUFMT$)
      DO WHILE PLYGUPOS& < n
        c = PLYSUB$(PLYGUFMT$, PLYGUPOS&, 1)
        nc = ""
        nnc = ""
        IF PLYGUPOS& + 1 < n THEN nc = PLYSUB$(PLYGUFMT$, PLYGUPOS& + 1, 1)
        IF PLYGUPOS& + 2 < n THEN nnc = PLYSUB$(PLYGUFMT$, PLYGUPOS& + 2, 1)
        SELECT CASE c
          CASE "*"
            IF nc = "*" THEN EXIT DO
          CASE "$"
            IF nc = "$" THEN EXIT DO
          CASE "+"
            IF nc = "#" OR (nc = "$" AND nnc = "$") OR (nc = "*" AND nnc = "*") OR (nc = "." AND nnc = "#") THEN EXIT DO
          CASE "!", "\", "&", "#"
            EXIT DO
          CASE "."
            IF nc = "#" THEN EXIT DO
          CASE "_"
            IF LEN(nc) > 0 THEN
              c = nc
              PLYGUPOS& = PLYGUPOS& + 1
            END IF
        END SELECT
        r = r + c
        PLYGUPOS& = PLYGUPOS& + 1
      LOOP
      PlyUsingText$ = r
    END FUNCTION

    ' A string in the next field: ! its first character, & all of it, \ \ as many characters as the field is wide
    FUNCTION PlyUsingStr$(BYVAL s AS STRING)
      DIM r AS STRING, c AS STRING, nc AS STRING, n AS LONG, strchars AS LONG, done AS LONG
      n = LEN(PLYGUFMT$)
      IF PLYGUPOS& >= n THEN PLYGUPOS& = 0
      r = PlyUsingText$
      strchars = -1
      DO WHILE PLYGUPOS& < n
        c = PLYSUB$(PLYGUFMT$, PLYGUPOS&, 1)
        nc = ""
        IF PLYGUPOS& + 1 < n THEN nc = PLYSUB$(PLYGUFMT$, PLYGUPOS& + 1, 1)
        done = -1
        SELECT CASE c
          CASE "!"
            IF LEN(s) > 0 THEN r = r + PLYSUB$(s, 0, 1) ELSE r = r + " "
            PLYGUPOS& = PLYGUPOS& + 1
          CASE "&"
            r = r + s
            PLYGUPOS& = PLYGUPOS& + 1
          CASE "\"
            IF strchars <> -1 OR nc = " " OR nc = "\" THEN
              IF strchars > 0 THEN
                strchars = strchars + 1
                r = r + PlyFix$(s, strchars)
                PLYGUPOS& = PLYGUPOS& + 1
              ELSE
                strchars = 1
                done = 0
              END IF
            END IF
          CASE " "
            IF strchars > -1 THEN
              strchars = strchars + 1
              done = 0
            END IF
        END SELECT
        IF done THEN EXIT DO
        PLYGUPOS& = PLYGUPOS& + 1
      LOOP
      PlyUsingStr$ = r + PlyUsingText$
    END FUNCTION

    ' A number in the next numeric field: kind 0 the integer q, 1 the DOUBLE d and 2 the SINGLE d, t Visual Basic's text of the real
    FUNCTION PlyUsingNum$(BYVAL q AS QUAD, BYVAL d AS DOUBLE, BYVAL t AS STRING, BYVAL kind AS LONG)
      DIM r AS STRING, c AS STRING, lc AS STRING, n AS LONG, i AS LONG
      DIM intdigs AS LONG, decdigs AS LONG, expdigs AS LONG, opts AS LONG
      DIM v AS QUAD, e AS LONG, flags AS LONG, scaled AS DOUBLE, p AS LONG
      n = LEN(PLYGUFMT$)
      IF PLYGUPOS& >= n THEN PLYGUPOS& = 0
      r = PlyUsingText$
      ' the field: opts 1 asterisks, 2 a dollar, 4 commas, 8 a sign at the end, 16 a sign at the start, 32 a plus sign, 64 &
      decdigs = -1
      DO WHILE PLYGUPOS& < n
        IF opts AND 72 THEN EXIT DO
        c = PLYSUB$(PLYGUFMT$, PLYGUPOS&, 1)
        SELECT CASE c
          CASE "#"
            IF expdigs <> 0 THEN EXIT DO
            IF decdigs <> -1 THEN decdigs = decdigs + 1 ELSE intdigs = intdigs + 1
          CASE "."
            IF decdigs <> -1 OR expdigs <> 0 THEN EXIT DO
            decdigs = 0
          CASE "*"
            IF intdigs = 0 AND decdigs = -1 THEN
              opts = opts OR 1
              intdigs = intdigs + 1
            ELSEIF intdigs = 1 AND lc = "*" THEN
              intdigs = intdigs + 1
            ELSE
              EXIT DO
            END IF
          CASE "$"
            IF lc = "*" THEN
              opts = opts OR 2
            ELSEIF intdigs = 0 AND decdigs = -1 THEN
              IF (opts AND 2) = 0 THEN opts = opts OR 2 ELSE intdigs = intdigs + 1
            ELSE
              EXIT DO
            END IF
          CASE ","
            IF decdigs <> -1 OR expdigs <> 0 THEN EXIT DO
            opts = opts OR 4
            intdigs = intdigs + 1
          CASE "+", "-"
            IF opts AND 16 THEN
              EXIT DO
            ELSEIF intdigs = 0 AND decdigs = -1 THEN
              IF c = "+" THEN opts = opts OR 32
              opts = opts OR 16
            ELSEIF expdigs = 0 OR expdigs >= 3 THEN
              IF c = "+" THEN opts = opts OR 32
              opts = opts OR 8
            ELSE
              EXIT DO
            END IF
          CASE "^"
            IF expdigs >= 5 THEN EXIT DO
            expdigs = expdigs + 1
          CASE "&"
            IF intdigs <> 0 OR decdigs <> -1 OR (opts AND 16) <> 0 THEN EXIT DO
            opts = opts OR 64
          CASE ELSE
            EXIT DO
        END SELECT
        PLYGUPOS& = PLYGUPOS& + 1
        lc = c
      LOOP

      ' the value as digits v times ten to the e, and flags 1 negative, 2 infinite, 4 indefinite, 8 not a number, 16 a real, 32 a SINGLE
      IF kind = 0 THEN
        IF q < 0 THEN
          flags = 1
          v = -q
        ELSE
          v = q
        END IF
      ELSE
        flags = 16
        IF kind = 2 THEN flags = 48
        IF PLYSUB$(t, 0, 1) = "-" THEN
          flags = flags OR 1
          t = PLYSUB$(t, 1, LEN(t) - 1)
        END IF
        IF PLYFIND(t, "#", 0) >= 0 THEN
          IF PLYFIND(t, "INF", 0) >= 0 THEN
            flags = flags OR 2
          ELSEIF PLYFIND(t, "IND", 0) >= 0 THEN
            flags = flags OR 4
          ELSE
            flags = flags OR 8
          END IF
          v = 1
        ELSE
          scaled = ABS(d)
          FOR i = 1 TO decdigs
            scaled = scaled * 10
          NEXT i
          IF expdigs < 3 AND (opts AND 64) = 0 AND scaled < 9D18 THEN
            ' a fixed field: the value times ten to the decimals, rounded half to even
            v = CQUD(scaled)
            IF decdigs > 0 THEN e = -decdigs
          ELSE
            ' else the significant digits of the text, and the power of ten of the last of them
            p = PLYFIND(t, "E", 0)
            IF p >= 0 THEN
              e = VAL(PLYSUB$(t, p + 1, LEN(t) - p - 1))
              t = PLYSUB$(t, 0, p)
            END IF
            p = PLYFIND(t, ".", 0)
            IF p >= 0 THEN
              e = e - (LEN(t) - p - 1)
              t = PLYSUB$(t, 0, p) + PLYSUB$(t, p + 1, LEN(t) - p - 1)
            END IF
            FOR i = 0 TO LEN(t) - 1
              v = v * 10 + PLYCODE(t, i) - 48
            NEXT i
            IF v = 0 THEN e = 0
          END IF
        END IF
      END IF
      PlyUsingNum$ = r + PlyUsingLay$(v, e, flags, intdigs, decdigs, expdigs, opts) + PlyUsingText$
    END FUNCTION

    ' The text of the digits v times ten to the e in a field of intdigs digits before the point, decdigs after it (-1 for no point) and expdigs carets
    FUNCTION PlyUsingLay$(BYVAL v AS QUAD, BYVAL e AS LONG, BYVAL flags AS LONG, BYVAL intdigs AS LONG, BYVAL decdigs AS LONG, BYVAL expdigs AS LONG, BYVAL opts AS LONG)
      DIM r AS STRING, chars AS STRING, pad AS STRING, expsign AS STRING
      DIM neg AS LONG, isfloat AS LONG, issng AS LONG, digs AS LONG, zdigs AS LONG, v0 AS QUAD, digs0 AS LONG, e0 AS LONG
      DIM toobig AS LONG, decpoint AS LONG, intdigs2 AS LONG, totdigs AS LONG, i AS LONG
      DIM commas AS LONG, atend AS LONG, atstart AS LONG, amp AS LONG
      neg = flags AND 1
      isfloat = flags AND 16
      issng = flags AND 32
      pad = " "
      IF opts AND 1 THEN pad = "*"
      commas = opts AND 4
      atend = opts AND 8
      atstart = opts AND 16
      amp = opts AND 64

      IF flags AND 14 THEN
        IF flags AND 2 THEN
          chars = "#INF"
        ELSEIF flags AND 4 THEN
          chars = "#IND"
        ELSE
          chars = "#NAN"
        END IF
        v = 11234
        e = -4
      END IF
      IF v <> 0 THEN digs = PlyUsingDigits&(v)

      IF amp THEN
        IF issng <> 0 AND digs > 7 THEN
          v = PlyUsingDiv&&(v, digs - 7)
          e = e + digs - 7
          digs = 7
          IF v = 0 THEN
            digs = 0
            e = -decdigs
          ELSEIF v = PlyUsingPow&&(digs) THEN
            v = 1
            e = e + digs
            digs = 1
          END IF
        END IF
        IF isfloat THEN
          DO WHILE digs > 1
            IF v MOD 10 <> 0 THEN EXIT DO
            v = v \ 10
            digs = digs - 1
            e = e + 1
          LOOP
        END IF
        IF digs + e > 0 THEN intdigs = digs + e ELSE intdigs = 1
        IF e < 0 THEN decdigs = -e
        IF isfloat THEN
          IF intdigs > 16 OR (issng <> 0 AND intdigs > 7) OR digs + e - 1 < -3 THEN
            intdigs = 1
            decdigs = digs - 1
            expdigs = 2 + PlyUsingDigits&(ABS(digs + e - 1))
            IF expdigs < 4 THEN expdigs = 3
          END IF
        END IF
        IF neg THEN atstart = 1
      END IF

      IF intdigs + 1 + decdigs > 2036 THEN
        decdigs = decdigs - ((intdigs + 1 + decdigs) - 2036)
        IF decdigs < -1 THEN
          intdigs = intdigs - (-1 - decdigs)
          decdigs = -1
        END IF
      END IF
      IF decdigs <= -1 THEN
        decdigs = 0
      ELSE
        decpoint = 1
      END IF

      IF atend THEN
        IF neg THEN
          r = "-"
        ELSEIF opts AND 32 THEN
          r = "+"
        ELSE
          r = " "
        END IF
      ELSEIF neg <> 0 AND atstart = 0 THEN
        atstart = 1
        intdigs = intdigs - 1
      END IF

      ' a fixed point, unless the number needs more than three digits more than the field has
      IF expdigs < 3 THEN
        r = STRING$(expdigs, "^") + r
        expdigs = 0
        v0 = v
        digs0 = digs
        e0 = e
        IF e < -decdigs THEN
          e = e + (-decdigs - e0)
          digs = digs - (-decdigs - e0)
          v = PlyUsingDiv&&(v, -decdigs - e0)
          IF v = 0 THEN
            digs = 0
            e = -decdigs
          ELSEIF v = PlyUsingPow&&(digs) THEN
            v = 1
            e = e + digs
            digs = 1
          END IF
        END IF
        intdigs2 = digs + e
        IF intdigs2 < 0 THEN intdigs2 = 0
        IF commas THEN intdigs2 = intdigs2 + (intdigs2 - 1) \ 3
        IF intdigs2 > intdigs + 3 THEN
          expdigs = 3
          toobig = 1
          v = v0
          digs = digs0
          e = e0
          zdigs = 0
        ELSE
          IF intdigs2 > intdigs THEN
            intdigs = intdigs2
            toobig = 1
          END IF
          IF e > -decdigs THEN
            zdigs = e + decdigs
            e = -decdigs
          END IF
        END IF
      END IF

      ' a floating point: the digits and E with the exponent
      IF expdigs > 0 THEN
        commas = 0
        IF intdigs = -1 OR (intdigs = 0 AND decdigs = 0) THEN
          intdigs = intdigs + 1
          toobig = 1
        END IF
        totdigs = intdigs + decdigs
        e = e + decdigs
        IF amp = 0 AND neg = 0 AND atstart = 0 AND atend = 0 THEN
          IF intdigs >= 1 AND totdigs > 1 THEN totdigs = totdigs - 1
        END IF
        IF v = 0 THEN
          e = 0
          zdigs = decdigs
        ELSEIF digs < totdigs THEN
          zdigs = totdigs - digs
          e = e - zdigs
        ELSEIF digs > totdigs THEN
          v = PlyUsingDiv&&(v, digs - totdigs)
          e = e + digs - totdigs
          digs = totdigs
          zdigs = 0
          IF v >= PlyUsingPow&&(digs) THEN
            v = v \ 10
            e = e + 1
          END IF
        ELSE
          zdigs = 0
        END IF
        IF e < 0 THEN
          expsign = "-"
          e = -e
        ELSE
          expsign = "+"
        END IF
        DO WHILE expdigs > 3
          r = PLYCHAR$(48 + e MOD 10) + r
          e = e \ 10
          expdigs = expdigs - 1
        LOOP
        IF e > 9 THEN
          DO
            r = PLYCHAR$(48 + e MOD 10) + r
            e = e \ 10
          LOOP WHILE e > 9
          r = "%" + PLYCHAR$(48 + e) + r
        ELSE
          r = PLYCHAR$(48 + e) + r
        END IF
        r = "E" + expsign + r
      END IF

      ' the text of a value that is no number, cut by the field
      IF LEN(chars) > 0 AND digs < 5 THEN
        toobig = 1
        IF digs > 1 THEN chars = PLYSUB$("$000", 0, digs - 1) ELSE chars = ""
      END IF

      IF decpoint THEN
        FOR i = 1 TO decdigs
          IF zdigs > 0 THEN
            r = "0" + r
            zdigs = zdigs - 1
          ELSEIF digs > 0 THEN
            IF LEN(chars) > 0 THEN
              r = PLYSUB$(chars, LEN(chars) - 1, 1) + r
              chars = PLYSUB$(chars, 0, LEN(chars) - 1)
            ELSE
              r = PLYCHAR$(48 + v MOD 10) + r
            END IF
            v = v \ 10
            digs = digs - 1
          ELSE
            r = "0" + r
          END IF
        NEXT i
        r = "." + r
      END IF

      i = 0
      DO
        IF commas <> 0 AND (i AND 3) = 3 AND digs > 0 THEN
          r = "," + r
        ELSEIF zdigs > 0 THEN
          r = "0" + r
          zdigs = zdigs - 1
        ELSEIF digs > 0 THEN
          IF LEN(chars) > 0 THEN
            r = PLYSUB$(chars, LEN(chars) - 1, 1) + r
            chars = PLYSUB$(chars, 0, LEN(chars) - 1)
          ELSE
            r = PLYCHAR$(48 + v MOD 10) + r
          END IF
          v = v \ 10
          digs = digs - 1
        ELSEIF i = 0 AND intdigs > 0 THEN
          r = "0" + r
        ELSE
          EXIT DO
        END IF
        i = i + 1
        intdigs = intdigs - 1
      LOOP

      IF opts AND 2 THEN r = "$" + r
      IF atstart THEN
        IF neg THEN
          r = "-" + r
        ELSEIF opts AND 32 THEN
          r = "+" + r
        ELSE
          r = pad + r
        END IF
      END IF
      IF intdigs > 0 THEN r = STRING$(intdigs, pad) + r
      IF toobig THEN r = "%" + r
      PlyUsingLay$ = r
    END FUNCTION

    ' The decimal digits of a number above 0
    FUNCTION PlyUsingDigits&(BYVAL a AS QUAD)
      DIM n AS LONG
      n = 1
      DO WHILE a >= 10
        a = a \ 10
        n = n + 1
      LOOP
      PlyUsingDigits& = n
    END FUNCTION

    ' Ten to the n, n from 0 to 18
    FUNCTION PlyUsingPow&&(BYVAL n AS LONG)
      DIM r AS QUAD, i AS LONG
      r = 1
      FOR i = 1 TO n
        r = r * 10
      NEXT i
      PlyUsingPow&& = r
    END FUNCTION

    ' a divided by ten to the n, a half rounded up
    FUNCTION PlyUsingDiv&&(BYVAL a AS QUAD, BYVAL n AS LONG)
      DIM b AS QUAD, r AS QUAD
      IF n > 18 THEN EXIT FUNCTION
      b = PlyUsingPow&&(n)
      r = a \ b
      IF a MOD b >= (b + 1) \ 2 THEN r = r + 1
      PlyUsingDiv&& = r
    END FUNCTION

    """;

}
