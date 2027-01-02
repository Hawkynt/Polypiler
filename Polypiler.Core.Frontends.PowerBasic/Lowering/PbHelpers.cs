namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The frontend's helpers, written in PowerBASIC and lowered by the frontend itself into the module of a
/// program that calls them: the string functions that clamp where the IR's operations trap, <c>VAL</c>,
/// the text of a number as <c>STR$</c> and <c>PRINT</c> write it, and <c>PRINT</c>'s column. Only the
/// helpers a program calls are lowered. Their parameters are all <c>BYVAL</c>. Besides PowerBASIC they
/// name the IR's operations, which only a helper may: <c>PLYSUB$(s, start, length)</c> (0-based),
/// <c>PLYCODE(s, index)</c>, <c>PLYCHAR$(code)</c>, <c>PLYFIND(s, needle, from)</c>, <c>PLYPARSE#(s)</c>
/// (.NET's invariant parse), <c>PLYVBTEXT$(real)</c> (Visual Basic's text of a <c>SINGLE</c> or a
/// <c>DOUBLE</c>), <c>PLYINTTEXT$(quad)</c>, the statement <c>PLYWRITE s</c> and the column
/// <c>PLYCOL</c>. The layout of a real follows PB-Compiler's runtime
/// (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, Runtime/Portable/PortableRuntime.Numbers.cs
/// and PortableRuntime.Strings.cs; LGPL-3.0-or-later).
/// </summary>
internal static class PbHelpers {

  public const string Source = """
    ' A string the program builds, no longer than n bytes: past it is error 15, "String too long" (#3985)
    FUNCTION PlyLimit$(BYVAL s AS STRING, BYVAL n AS LONG)
      IF LEN(s) > n THEN PlyError 15
      PlyLimit$ = s
    END FUNCTION

    FUNCTION PlyLeft$(BYVAL s AS STRING, BYVAL n AS LONG)
      IF n >= LEN(s) THEN
        PlyLeft$ = s
      ELSEIF n > 0 THEN
        PlyLeft$ = PLYSUB$(s, 0, n)
      END IF
    END FUNCTION

    FUNCTION PlyRight$(BYVAL s AS STRING, BYVAL n AS LONG)
      IF n >= LEN(s) THEN
        PlyRight$ = s
      ELSEIF n > 0 THEN
        PlyRight$ = PLYSUB$(s, LEN(s) - n, n)
      END IF
    END FUNCTION

    ' MID$(s, start[, n]): n below zero takes the rest
    FUNCTION PlyMid$(BYVAL s AS STRING, BYVAL start AS LONG, BYVAL n AS LONG)
      DIM size AS LONG
      size = LEN(s)
      IF start < 1 THEN start = 1
      IF start > size THEN EXIT FUNCTION
      IF n < 0 OR n > size - start + 1 THEN n = size - start + 1
      IF n > 0 THEN PlyMid$ = PLYSUB$(s, start - 1, n)
    END FUNCTION

    ' MID$(t, start[, n]) = v: v written over t from start, never past its end
    FUNCTION PlyMidSet$(BYVAL t AS STRING, BYVAL start AS LONG, BYVAL n AS LONG, BYVAL v AS STRING)
      DIM size AS LONG
      size = LEN(t)
      IF start < 1 THEN start = 1
      IF n < 0 OR n > LEN(v) THEN n = LEN(v)
      IF n > size - start + 1 THEN n = size - start + 1
      IF n <= 0 THEN
        PlyMidSet$ = t
      ELSE
        PlyMidSet$ = PLYSUB$(t, 0, start - 1) + PLYSUB$(v, 0, n) + PLYSUB$(t, start - 1 + n, size - start + 1 - n)
      END IF
    END FUNCTION

    ' INSTR([start,] s, t): an empty needle is found at start while start is within s
    FUNCTION PlyInstr&(BYVAL start AS LONG, BYVAL s AS STRING, BYVAL t AS STRING)
      IF start < 1 THEN start = 1
      IF LEN(t) = 0 THEN
        IF start <= LEN(s) THEN PlyInstr& = start
        EXIT FUNCTION
      END IF
      IF start > LEN(s) THEN EXIT FUNCTION
      PlyInstr& = PLYFIND(s, t, start - 1) + 1
    END FUNCTION

    FUNCTION PlyUcase$(BYVAL s AS STRING)
      DIM i AS LONG, c AS LONG, r AS STRING
      FOR i = 0 TO LEN(s) - 1
        c = PLYCODE(s, i)
        IF c >= 97 AND c <= 122 THEN c = c - 32
        r = r + PLYCHAR$(c)
      NEXT i
      PlyUcase$ = r
    END FUNCTION

    FUNCTION PlyLcase$(BYVAL s AS STRING)
      DIM i AS LONG, c AS LONG, r AS STRING
      FOR i = 0 TO LEN(s) - 1
        c = PLYCODE(s, i)
        IF c >= 65 AND c <= 90 THEN c = c + 32
        r = r + PLYCHAR$(c)
      NEXT i
      PlyLcase$ = r
    END FUNCTION

    FUNCTION PlyLtrim$(BYVAL s AS STRING)
      DIM i AS LONG
      DO WHILE i < LEN(s)
        IF PLYCODE(s, i) <> 32 THEN EXIT DO
        INCR i
      LOOP
      PlyLtrim$ = PLYSUB$(s, i, LEN(s) - i)
    END FUNCTION

    FUNCTION PlyRtrim$(BYVAL s AS STRING)
      DIM n AS LONG
      n = LEN(s)
      DO WHILE n > 0
        IF PLYCODE(s, n - 1) <> 32 THEN EXIT DO
        DECR n
      LOOP
      PlyRtrim$ = PLYSUB$(s, 0, n)
    END FUNCTION

    ' ASC: the code of the first character, -1 of an empty string
    FUNCTION PlyAsc%(BYVAL s AS STRING)
      IF LEN(s) = 0 THEN PlyAsc% = -1 ELSE PlyAsc% = PLYCODE(s, 0)
    END FUNCTION

    ' A string assigned to a fixed-length one: cut, or padded with spaces
    FUNCTION PlyFix$(BYVAL s AS STRING, BYVAL n AS LONG)
      IF LEN(s) >= n THEN PlyFix$ = PLYSUB$(s, 0, n) ELSE PlyFix$ = s + SPACE$(n - LEN(s))
    END FUNCTION

    ' the bytes of a union with b written over them at offset o
    FUNCTION PlyOverlay$(BYVAL s AS STRING, BYVAL o AS LONG, BYVAL b AS STRING)
      PlyOverlay$ = PLYSUB$(s, 0, o) + b + PLYSUB$(s, o + LEN(b), LEN(s) - o - LEN(b))
    END FUNCTION

    ' ASCIIZ * n: the characters before the first NUL, at most n - 1 of them
    FUNCTION PlyAsciiz$(BYVAL s AS STRING, BYVAL n AS LONG)
      DIM e AS LONG
      e = INSTR(s, CHR$(0))
      IF e > 0 THEN s = PLYSUB$(s, 0, e - 1)
      IF LEN(s) >= n THEN PlyAsciiz$ = PLYSUB$(s, 0, n - 1) ELSE PlyAsciiz$ = s
    END FUNCTION

    ' the n bytes of an ASCIIZ * n string in a record: its characters, then NULs
    FUNCTION PlyFixNul$(BYVAL s AS STRING, BYVAL n AS LONG)
      PlyFixNul$ = s + STRING$(n - LEN(s), 0)
    END FUNCTION

    ' STR$ of an integer: the sign slot, then the digits
    FUNCTION PlyStrInt$(BYVAL n AS QUAD)
      IF n < 0 THEN PlyStrInt$ = PLYINTTEXT$(n) ELSE PlyStrInt$ = " " + PLYINTTEXT$(n)
    END FUNCTION

    FUNCTION PlyStrSingle$(BYVAL x AS SINGLE)
      PlyStrSingle$ = PlyLayout$(PLYVBTEXT$(x), 7)
    END FUNCTION

    ' A SINGLE the x87 holds wider, such as a quotient or a product of integers: its value rounded to seven
    ' significant digits, not the SINGLE nearest to it.
    FUNCTION PlyStrWide$(BYVAL x AS DOUBLE)
      DIM e AS LONG, r AS DOUBLE
      IF x = 0 THEN PlyStrWide$ = PlyLayout$(PLYVBTEXT$(x), 7): EXIT FUNCTION
      e = INT(LOG(ABS(x)) / LOG(10#))
      IF ABS(x) >= 10# ^ (e + 1) THEN e = e + 1
      IF ABS(x) < 10# ^ e THEN e = e - 1
      IF e <= 6 THEN
        r = x * 10# ^ (6 - e)
        r = INT(r + .5#) / 10# ^ (6 - e)
      ELSE
        r = x / 10# ^ (e - 6)
        r = INT(r + .5#) * 10# ^ (e - 6)
      END IF
      PlyStrWide$ = PlyLayout$(PLYVBTEXT$(r), 7)
    END FUNCTION

    FUNCTION PlyStrDouble$(BYVAL x AS DOUBLE)
      PlyStrDouble$ = PlyLayout$(PLYVBTEXT$(x), 15)
    END FUNCTION

    ' Visual Basic's text of a real - its significant digits, already rounded - laid out as BASIC lays
    ' it out: the sign slot, no zero before the point of a fraction, and E notation below 1E-7 and from
    ' as many integer digits as are significant on.
    FUNCTION PlyLayout$(BYVAL t AS STRING, BYVAL digits AS LONG)
      DIM sign AS STRING, m AS STRING, p AS LONG, e AS LONG, i AS LONG, n AS LONG, r AS STRING
      sign = " "
      IF PLYCODE(t, 0) = 45 THEN
        sign = "-"
        t = PLYSUB$(t, 1, LEN(t) - 1)
      END IF
      IF PLYCODE(t, 0) < 48 OR PLYCODE(t, 0) > 57 THEN
        PlyLayout$ = sign + t
        EXIT FUNCTION
      END IF
      p = PLYFIND(t, "E", 0)
      IF p >= 0 THEN
        e = PLYPARSE#(PLYSUB$(t, p + 1, LEN(t) - p - 1))
        t = PLYSUB$(t, 0, p)
      END IF
      p = PLYFIND(t, ".", 0)
      IF p < 0 THEN
        p = LEN(t)
      ELSE
        t = PLYSUB$(t, 0, p) + PLYSUB$(t, p + 1, LEN(t) - p - 1)
      END IF
      ' the first significant digit
      DO WHILE i < LEN(t) - 1
        IF PLYCODE(t, i) <> 48 THEN EXIT DO
        INCR i
      LOOP
      m = PLYSUB$(t, i, LEN(t) - i)
      n = LEN(m)
      DO WHILE n > 1
        IF PLYCODE(m, n - 1) <> 48 THEN EXIT DO
        DECR n
      LOOP
      m = PLYSUB$(m, 0, n)
      IF m = "0" THEN
        PlyLayout$ = " 0"
        EXIT FUNCTION
      END IF
      e = e + p - i - 1
      IF e < -7 OR e >= digits THEN
        r = PLYSUB$(m, 0, 1)
        IF n > 1 THEN r = r + "." + PLYSUB$(m, 1, n - 1)
        IF e < 0 THEN r = r + "E-" + PLYINTTEXT$(-e) ELSE r = r + "E+" + PLYINTTEXT$(e)
      ELSEIF e >= 0 THEN
        IF n > e + 1 THEN
          r = PLYSUB$(m, 0, e + 1) + "." + PLYSUB$(m, e + 1, n - e - 1)
        ELSE
          r = m + STRING$(e + 1 - n, "0")
        END IF
      ELSE
        r = "." + STRING$(-1 - e, "0") + m
      END IF
      PlyLayout$ = sign + r
    END FUNCTION

    ' VAL: blanks skipped, before the number and between its digits; a sign; an &H, &O or &B integer
    ' (a 16-bit pattern reads as signed) or digits, a point, digits and an E or D exponent. The first
    ' character that cannot continue the number ends it; no number at all is 0.
    FUNCTION PlyVal#(BYVAL s AS STRING)
      DIM i AS LONG, size AS LONG, c AS LONG, t AS STRING, digits AS LONG, point AS LONG
      DIM radix AS LONG, d AS LONG, total AS QUAD, x AS STRING
      size = LEN(s)
      DO WHILE i < size
        IF PLYCODE(s, i) <> 32 THEN EXIT DO
        INCR i
      LOOP
      IF i < size THEN
        c = PLYCODE(s, i)
        IF c = 45 THEN
          t = "-"
          INCR i
        ELSEIF c = 43 THEN
          INCR i
        END IF
      END IF
      DO WHILE i < size
        IF PLYCODE(s, i) <> 32 THEN EXIT DO
        INCR i
      LOOP
      IF i < size THEN
        IF PLYCODE(s, i) = 38 THEN
          INCR i
          radix = 8
          IF i < size THEN
            c = PLYCODE(s, i)
            IF c = 72 OR c = 104 THEN
              radix = 16
              INCR i
            ELSEIF c = 66 OR c = 98 THEN
              radix = 2
              INCR i
            ELSEIF c = 79 OR c = 111 THEN
              INCR i
            END IF
          END IF
          DO WHILE i < size
            c = PLYCODE(s, i)
            d = 99
            IF c >= 48 AND c <= 57 THEN d = c - 48
            IF c >= 65 AND c <= 70 THEN d = c - 55
            IF c >= 97 AND c <= 102 THEN d = c - 87
            IF d >= radix THEN EXIT DO
            total = total * radix + d
            INCR i
          LOOP
          IF total > 32767 AND total <= 65535 THEN total = total - 65536
          IF t = "-" THEN PlyVal# = -total ELSE PlyVal# = total
          EXIT FUNCTION
        END IF
      END IF
      DO WHILE i < size
        c = PLYCODE(s, i)
        IF c >= 48 AND c <= 57 THEN
          t = t + PLYCHAR$(c)
          INCR digits
        ELSEIF c = 46 AND point = 0 THEN
          t = t + "."
          point = 1
        ELSEIF c <> 32 THEN
          EXIT DO
        END IF
        INCR i
      LOOP
      IF digits = 0 THEN EXIT FUNCTION
      IF i < size THEN
        c = PLYCODE(s, i)
        IF c = 69 OR c = 101 OR c = 68 OR c = 100 THEN
          INCR i
          x = "E"
          IF i < size THEN
            c = PLYCODE(s, i)
            IF c = 45 OR c = 43 THEN
              x = x + PLYCHAR$(c)
              INCR i
            END IF
          END IF
          digits = 0
          DO WHILE i < size
            c = PLYCODE(s, i)
            IF c < 48 OR c > 57 THEN EXIT DO
            x = x + PLYCHAR$(c)
            INCR digits
            INCR i
          LOOP
          IF digits > 0 THEN t = t + x
        END IF
      END IF
      PlyVal# = PLYPARSE#(t)
    END FUNCTION

    ' pb36's shifts and rotates of w bits whose operands stand once: every count is defined (#4233)
    FUNCTION PlyShl&&(BYVAL v AS QUAD, BYVAL n AS QUAD, BYVAL w AS LONG)
      DIM k AS LONG
      IF n >= 0 AND n < w THEN
        k = n
        SHIFT LEFT v, k
        PlyShl&& = v
      END IF
    END FUNCTION

    FUNCTION PlyShr&&(BYVAL v AS QUAD, BYVAL n AS QUAD, BYVAL w AS LONG)
      DIM k AS LONG
      IF n >= 0 AND n < w THEN
        k = n
        SHIFT RIGHT v, k
        PlyShr&& = v
      END IF
    END FUNCTION

    FUNCTION PlySar&&(BYVAL v AS QUAD, BYVAL n AS QUAD, BYVAL w AS LONG)
      DIM k AS LONG
      k = w - 1
      IF n >= 0 AND n < w THEN k = n
      IF v < 0 THEN
        v = NOT v
        SHIFT RIGHT v, k
        PlySar&& = NOT v
      ELSE
        SHIFT RIGHT v, k
        PlySar&& = v
      END IF
    END FUNCTION

    FUNCTION PlyRol&&(BYVAL v AS QUAD, BYVAL n AS QUAD, BYVAL w AS LONG)
      DIM k AS LONG, low AS QUAD
      k = n AND (w - 1)
      IF k > 0 THEN
        low = v
        SHIFT LEFT v, k
        SHIFT RIGHT low, w - k
        PlyRol&& = v OR low
      ELSE
        PlyRol&& = v
      END IF
    END FUNCTION

    ' PRINT's output, its column, which a comma and TAB move to, and its row, which stops at the
    ' bottom of a 25-line screen
    SUB PlyOut(BYVAL s AS STRING)
      DIM i AS LONG
      PLYWRITE s
      i = PLYLAST(s, PLYCHAR$(10))
      IF i < 0 THEN
        PLYCOL = PLYCOL + LEN(s)
      ELSE
        PLYCOL = LEN(s) - i - 1
        i = PLYFIND(s, PLYCHAR$(10), 0)
        DO WHILE i >= 0
          IF PLYGROW& < 24 THEN INCR PLYGROW&
          i = PLYFIND(s, PLYCHAR$(10), i + 1)
        LOOP
      END IF
    END SUB

    SUB PlyLine
      PLYWRITE PLYCHAR$(10)
      PLYCOL = 0
      IF PLYGROW& < 24 THEN INCR PLYGROW&
    END SUB

    SUB PlyZone
      PlyOut SPACE$(14 - PLYCOL MOD 14)
    END SUB

    SUB PlyTab(BYVAL n AS LONG)
      IF n < 1 THEN n = 1
      IF PLYCOL > n - 1 THEN PlyLine
      PlyOut SPACE$(n - 1 - PLYCOL)
    END SUB
    """;

}
