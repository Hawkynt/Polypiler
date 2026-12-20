namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The helpers of the run-time library's random numbers, clock, process and screen, written in PowerBASIC
/// as <see cref="PbHelpers"/> are. Besides the primitives those name they use <c>PLYCLOCK&amp;&amp;</c> (the
/// wall clock in nanoseconds since 1970), <c>PLYZONE&amp;&amp;(t)</c> (the seconds east of UTC at an instant),
/// <c>PLYARGC</c> and <c>PLYARG$(i)</c> (the program's arguments after its name) and the statement
/// <c>PLYSLEEP n</c> (a wait of <c>n</c> nanoseconds). The generator, the clock's seed, the date and the
/// row of the cursor follow PB-Compiler's portable runtime
/// (Hawkynt/PB-Compiler@0d73acbea185a2597357d53f7ce9acb44758ba76, Runtime/Portable/PortableRuntime.Random.cs,
/// PortableRuntime.Clock.cs and PortableRuntime.Process.cs; LGPL-3.0-or-later).
/// </summary>
internal static class PbRuntimeHelpers {

  public const string Source = """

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

    ' DATE$ as MM-DD-YYYY: the civil date of the day count, by Howard Hinnant's days-to-civil algorithm
    FUNCTION PlyDate$
      DIM z AS LONG, era AS LONG, doe AS LONG, yoe AS LONG, y AS LONG, doy AS LONG, mp AS LONG, d AS LONG, m AS LONG
      z = PlyDays&(PlyNow&&) + 719468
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
    """;

}
