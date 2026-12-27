namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The helpers of the run-time library's random numbers, clock, process and screen, written in PowerBASIC
/// as <see cref="PbHelpers"/> are. Besides the primitives those name they use <c>PLYCLOCK&amp;&amp;</c> (the
/// wall clock in nanoseconds since 1970), <c>PLYZONE&amp;&amp;(t)</c> (the seconds east of UTC at an instant),
/// <c>PLYARGC</c> and <c>PLYARG$(i)</c> (the program's arguments after its name) and the statement
/// <c>PLYSLEEP n</c> (a wait of <c>n</c> nanoseconds). The generator, the clock's seed, the date and the
/// row of the cursor follow PB-Compiler's portable runtime
/// (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, Runtime/Portable/PortableRuntime.Random.cs,
/// PortableRuntime.Clock.cs, PortableRuntime.Process.cs and PortableRuntime.Interrupts.cs; LGPL-3.0-or-later).
/// </summary>
internal static class PbRuntimeHelpers {

  public const string Source = """

    ' FIX: a decimal held in a QUAD scaled by ten to the power of pbvFixDigits. A value is stored as its
    ' product with that power in double precision, rounded to the nearest and a tie to the even one:
    ' 2.555 (a SINGLE a little above it) is 2.56, 1.005# is 1 and .125 is .12, as PB-Compiler's build stores them.
    FUNCTION PlyFixOf&&(BYVAL v AS DOUBLE)
      PlyFixOf&& = v * 10# ^ pbvFixDigits
    END FUNCTION

    FUNCTION PlyFixGet#(BYVAL n AS QUAD)
      PlyFixGet# = n / 10# ^ pbvFixDigits
    END FUNCTION

    ' RND: seed = seed * 1103515245 + 12345 in 32 bits, the high word's low fifteen bits over 32768.
    ' The seed is kept XOR its first value, &H12345678, so that the global starts at zero.
    FUNCTION PlyRnd#
      DIM s AS QUAD
      s = PLYGSEED& XOR 305419896
      IF s < 0 THEN s = s + 4294967296
      s = (s * 1103515245 + 12345) MOD 4294967296
      PlyRnd# = ((s \ 65536) AND 32767) / 32768#
      s = s XOR 305419896
      IF s > 2147483647 THEN s = s - 4294967296
      PLYGSEED& = s
    END FUNCTION

    FUNCTION PlyRndRange&(BYVAL a AS LONG, BYVAL b AS LONG)
      PlyRndRange& = a + FIX((b - a + 1) * PlyRnd#)
    END FUNCTION

    SUB PlyRandomize(BYVAL n AS LONG)
      PLYGSEED& = n XOR 305419896
    END SUB

    ' RANDOMIZE without a seed: the days since 1970 times 8640000 XOR the hundredths since midnight
    SUB PlyRandomizeClock
      DIM t AS QUAD, s AS QUAD
      t = PlyNow&&
      s = ((PlyDays&(t) * 8640000) MOD 4294967296) XOR PlyHundredths&(t)
      IF s < 0 THEN s = s + 4294967296
      IF s > 2147483647 THEN s = s - 4294967296
      PlyRandomize s
    END SUB

    ' The local time in nanoseconds since 1970, read once
    FUNCTION PlyNow&&
      DIM w AS QUAD
      w = PLYCLOCK&&
      PlyNow&& = w + PLYUTCOFFSET&&(w) * 1000000000
    END FUNCTION

    FUNCTION PlyDays&(BYVAL t AS QUAD)
      DIM d AS QUAD
      d = t \ 86400000000000
      IF d * 86400000000000 > t THEN DECR d
      PlyDays& = d
    END FUNCTION

    FUNCTION PlyHundredths&(BYVAL t AS QUAD)
      PlyHundredths& = (t - PlyDays&(t) * 86400000000000) \ 10000000
    END FUNCTION

    FUNCTION PlyTimer#
      PlyTimer# = PlyHundredths&(PlyNow&&) / 100#
    END FUNCTION

    FUNCTION PlyTwo$(BYVAL n AS LONG)
      PlyTwo$ = PLYCHAR$(48 + n \ 10) + PLYCHAR$(48 + n MOD 10)
    END FUNCTION

    FUNCTION PlyTime$
      DIM s AS LONG
      s = PlyHundredths&(PlyNow&&) \ 100
      PlyTime$ = PlyTwo$(s \ 3600) + ":" + PlyTwo$((s \ 60) MOD 60) + ":" + PlyTwo$(s MOD 60)
    END FUNCTION

    ' The civil date of a day count since 1970, by Howard Hinnant's days-to-civil algorithm
    SUB PlyCivil(BYVAL z AS LONG, y AS LONG, m AS LONG, d AS LONG)
      DIM era AS LONG, doe AS LONG, yoe AS LONG, doy AS LONG, mp AS LONG
      z = z + 719468
      era = z \ 146097
      doe = z - era * 146097
      yoe = (doe - doe \ 1460 + doe \ 36524 - doe \ 146096) \ 365
      y = yoe + era * 400
      doy = doe - (365 * yoe + yoe \ 4 - yoe \ 100)
      mp = (5 * doy + 2) \ 153
      d = doy - (153 * mp + 2) \ 5 + 1
      IF mp < 10 THEN
        m = mp + 3
      ELSE
        m = mp - 9
      END IF
      IF m <= 2 THEN INCR y
    END SUB

    ' DATE$ as MM-DD-YYYY
    FUNCTION PlyDate$
      DIM y AS LONG, m AS LONG, d AS LONG
      PlyCivil PlyDays&(PlyNow&&), y, m, d
      PlyDate$ = PlyTwo$(m) + "-" + PlyTwo$(d) + "-" + PlyTwo$(y \ 100) + PlyTwo$(y MOD 100)
    END FUNCTION

    ' COMMAND$: the words after the program's name, a space apart
    FUNCTION PlyCommand$
      DIM i AS LONG, t AS STRING
      FOR i = 0 TO PLYARGC - 1
        IF i > 0 THEN t = t + " "
        t = t + PLYARG$(i)
      NEXT
      PlyCommand$ = t
    END FUNCTION

    ' DELAY: seconds, rounded to hundredths
    SUB PlyDelay(BYVAL s AS DOUBLE)
      DIM h AS QUAD
      h = CQUD(s * 100)
      IF h > 0 THEN PLYSLEEP h * 10000000
    END SUB

    ' SLEEP n: n seconds, or for 0 until a key is pressed, the key used up
    SUB PlySleep(BYVAL s AS DOUBLE)
      DIM k AS STRING
      IF s = 0 THEN
        k = PlyKeys$(1)
      ELSE
        PlyDelay s
      END IF
    END SUB

    ' The cursor: CLS homes it, LOCATE moves it, a row or column of 0 being the one left out
    SUB PlyCls
      PLYCOL = 0
      PLYGROW& = 0
    END SUB

    SUB PlyLocate(BYVAL r AS LONG, BYVAL c AS LONG)
      IF r > 0 THEN PLYGROW& = r - 1
      IF c > 0 THEN PLYCOL = c - 1
    END SUB

    FUNCTION PlyCsrlin%
      PlyCsrlin% = PLYGROW& + 1
    END FUNCTION

    ' INSTAT: -1 while standard input has a key left
    FUNCTION PlyInstat%
      IF PlyStdin& > 0 THEN PlyInstat% = -1
    END FUNCTION

    FUNCTION PlyPos%
      PlyPos% = PLYCOL + 1
    END FUNCTION

    ' REG and CALL INTERRUPT: the registers as DOS keeps them for INTERRUPT, words in PLYTREG&(0 TO 9) -
    ' 0 the flags, then AX, BX, CX, DX, SI, DI, BP, DS and ES; a register past them is left alone and reads 0
    SUB PlyRegSet(BYVAL n AS LONG, BYVAL v AS LONG)
      IF n >= 0 AND n < 10 THEN PLYTREG&(n) = v AND 65535
    END SUB

    FUNCTION PlyReg%(BYVAL n AS LONG)
      DIM v AS LONG
      IF n >= 0 AND n < 10 THEN v = PLYTREG&(n)
      IF v > 32767 THEN v = v - 65536
      PlyReg% = v
    END FUNCTION

    ' A register's low byte replaced, its high one kept: AL of AX
    SUB PlyRegLow(BYVAL n AS LONG, BYVAL v AS LONG)
      PLYTREG&(n) = (PLYTREG&(n) AND 65280) OR (v AND 255)
    END SUB

    ' The code of the next key of standard input, used up, 0 at its end
    FUNCTION PlyKeyCode&
      DIM k AS STRING
      k = PlyKeys$(1)
      IF LEN(k) THEN PlyKeyCode& = PLYCODE(k, 0)
    END FUNCTION

    ' An interrupt answered as DOS and the BIOS answer the services a program asks for most, the carry
    ' clear; any other service leaves the registers as they were and sets the carry
    SUB PlyInterrupt(BYVAL i AS LONG)
      DIM t AS QUAD, h AS LONG, y AS LONG, m AS LONG, d AS LONG
      PLYTREG&(0) = PLYTREG&(0) AND 65534
      SELECT CASE (i AND 255) * 256 + PLYTREG&(1) \ 256
        CASE &H2101
          h = PlyKeyCode&
          IF h THEN PlyOut PLYCHAR$(h)
          PlyRegLow 1, h
        CASE &H2102
          PlyOut PLYCHAR$(PLYTREG&(4) AND 255)
        CASE &H2107, &H2108
          PlyRegLow 1, PlyKeyCode&
        CASE &H210B
          IF PlyStdin& > 0 THEN PlyRegLow 1, 255 ELSE PlyRegLow 1, 0
        CASE &H212A
          t = PlyNow&&
          PlyCivil PlyDays&(t), y, m, d
          PLYTREG&(3) = y
          PLYTREG&(4) = m * 256 + d
          ' 1 January 1970 was a Thursday, day 4 of DOS's week
          PlyRegLow 1, (PlyDays&(t) + 4) MOD 7
        CASE &H212C
          h = PlyHundredths&(PlyNow&&)
          PLYTREG&(3) = (h \ 360000) * 256 + (h \ 6000) MOD 60
          PLYTREG&(4) = ((h \ 100) MOD 60) * 256 + h MOD 100
        CASE &H2130
          PLYTREG&(1) = 5
        CASE &H214C
          PLYEXIT PLYTREG&(1) AND 255
        CASE &H1000
          PlyCls
        CASE &H1002
          PLYGROW& = PLYTREG&(4) \ 256
          PLYCOL = PLYTREG&(4) AND 255
        CASE &H1003
          PLYTREG&(4) = PLYGROW& * 256 + PLYCOL
        CASE &H100E
          PlyOut PLYCHAR$(PLYTREG&(1) AND 255)
        CASE &H1600
          PLYTREG&(1) = PlyKeyCode&
        CASE &H1601
          IF PlyStdin& > 0 THEN
            PLYTREG&(0) = PLYTREG&(0) AND 65471
            PLYTREG&(1) = PLYCODE(PLYTDATA$(0), PLYTPOS&(0))
          ELSE
            PLYTREG&(0) = PLYTREG&(0) OR 64
          END IF
        CASE &H1A00
          h = PlyHundredths&(PlyNow&&) * 182& \ 1000
          PLYTREG&(3) = h \ 65536
          PLYTREG&(4) = h AND 65535
          PlyRegLow 1, 0
        CASE ELSE
          PLYTREG&(0) = PLYTREG&(0) OR 1
      END SELECT
    END SUB

    ' CHAIN: the program a target names is the one that runs when the two names agree without their
    ' directories and extensions, which the next pass of Main starts; any other is error 53
    SUB PlyChain(BYVAL target AS STRING)
      IF PlyProgramName$(target) <> PlyProgramName$(PLYPROGRAM$) THEN PlyError 53
      PLYGCHAIN% = 1
    END SUB

    FUNCTION PlyProgramName$(BYVAL p AS STRING)
      DIM i AS LONG, j AS LONG
      p = UCASE$(p)
      i = PLYLAST(p, "\")
      j = PLYLAST(p, "/") : IF j > i THEN i = j
      j = PLYLAST(p, ":") : IF j > i THEN i = j
      p = MID$(p, i + 2)
      i = PLYLAST(p, ".") : IF i >= 0 THEN p = LEFT$(p, i)
      PlyProgramName$ = p
    END FUNCTION
    """;

}
