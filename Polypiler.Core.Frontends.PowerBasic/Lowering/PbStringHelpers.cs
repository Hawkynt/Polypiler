namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The helpers of the string functions that search a string for another or for a set of characters, of
/// <c>LSET</c>, <c>RSET</c> and the <c>ASC</c> statement, and of the directories, written in PowerBASIC as
/// <see cref="PbHelpers"/> are. Besides the primitives those name they use <c>PLYENV$(name)</c> (a variable
/// of the environment, empty where it is not set), <c>PLYDIRCOUNT(path)</c> and <c>PLYDIRNAME$(path, i)</c>
/// (the entries of a directory in ordinal order) and the statements <c>PLYMAKEDIR path</c> and
/// <c>PLYREMOVEDIR path</c>, which set <c>PLYIOSTATUS</c> to the error a failure is. The behaviour is that
/// of PB-Compiler's portable runtime (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e,
/// Runtime/Portable/PortableRuntime.Text.cs and PortableRuntime.Directory.cs; LGPL-3.0-or-later): an
/// empty pattern occurs nowhere, occurrences do not overlap, and a mask of <c>DIR$</c> matches without
/// regard to case, <c>*</c> any run of characters and <c>?</c> any one.
/// </summary>
internal static class PbStringHelpers {

  public const string Source = """

    ' Whether a character is one of a set
    FUNCTION PlyInSet&(BYVAL c AS LONG, BYVAL set AS STRING)
      DIM k AS LONG
      FOR k = 0 TO LEN(set) - 1
        IF PLYCODE(set, k) = c THEN
          PlyInSet& = -1
          EXIT FUNCTION
        END IF
      NEXT
    END FUNCTION

    ' INSTR ANY and VERIFY: the first position from start whose character is (member) or is not in the set
    FUNCTION PlyScan&(BYVAL start AS LONG, BYVAL s AS STRING, BYVAL set AS STRING, BYVAL member AS LONG)
      DIM i AS LONG
      IF start < 1 THEN start = 1
      FOR i = start TO LEN(s)
        IF (PlyInSet&(PLYCODE(s, i - 1), set) <> 0) = (member <> 0) THEN
          PlyScan& = i
          EXIT FUNCTION
        END IF
      NEXT
    END FUNCTION

    ' TALLY: the occurrences that do not overlap; an empty match occurs nowhere
    FUNCTION PlyTally&(BYVAL s AS STRING, BYVAL m AS STRING)
      DIM i AS LONG, n AS LONG
      IF LEN(m) = 0 THEN EXIT FUNCTION
      i = PLYFIND(s, m, 0)
      DO WHILE i >= 0
        INCR n
        i = PLYFIND(s, m, i + LEN(m))
      LOOP
      PlyTally& = n
    END FUNCTION

    FUNCTION PlyTallyAny&(BYVAL s AS STRING, BYVAL set AS STRING)
      DIM i AS LONG, n AS LONG
      FOR i = 0 TO LEN(s) - 1
        IF PlyInSet&(PLYCODE(s, i), set) THEN INCR n
      NEXT
      PlyTallyAny& = n
    END FUNCTION

    ' EXTRACT$: what comes before the first match, all of the string where there is none
    FUNCTION PlyExtract$(BYVAL s AS STRING, BYVAL m AS STRING)
      DIM i AS LONG
      i = PLYFIND(s, m, 0)
      IF i < 0 THEN PlyExtract$ = s ELSE PlyExtract$ = PLYSUB$(s, 0, i)
    END FUNCTION

    FUNCTION PlyExtractAny$(BYVAL s AS STRING, BYVAL set AS STRING)
      DIM i AS LONG
      i = PlyScan&(1, s, set, -1)
      IF i = 0 THEN PlyExtractAny$ = s ELSE PlyExtractAny$ = PLYSUB$(s, 0, i - 1)
    END FUNCTION

    ' REMOVE$ and REPLACE: every occurrence from the left, cut out or replaced; an empty match changes nothing
    FUNCTION PlySubstitute$(BYVAL s AS STRING, BYVAL m AS STRING, BYVAL w AS STRING)
      IF LEN(m) = 0 THEN
        PlySubstitute$ = s
      ELSE
        PlySubstitute$ = PLYREPLACE$(s, m, w)
      END IF
    END FUNCTION

    ' REMOVE$ ANY: the string without the characters of the set
    FUNCTION PlyRemoveAny$(BYVAL s AS STRING, BYVAL set AS STRING)
      DIM i AS LONG, r AS STRING
      FOR i = 0 TO LEN(s) - 1
        IF PlyInSet&(PLYCODE(s, i), set) = 0 THEN r = r + PLYSUB$(s, i, 1)
      NEXT
      PlyRemoveAny$ = r
    END FUNCTION

    ' LSET and RSET: the value in the length of the target, blank-padded, its leftmost characters when longer
    FUNCTION PlyJustify$(BYVAL t AS STRING, BYVAL v AS STRING, BYVAL toright AS LONG)
      DIM size AS LONG
      size = LEN(t)
      IF LEN(v) >= size THEN
        PlyJustify$ = PLYSUB$(v, 0, size)
      ELSEIF toright THEN
        PlyJustify$ = SPACE$(size - LEN(v)) + v
      ELSE
        PlyJustify$ = v + SPACE$(size - LEN(v))
      END IF
    END FUNCTION

    ' ASC(s, n): the code of the character at a position from 1 on, 0 past the end
    FUNCTION PlyAscAt%(BYVAL s AS STRING, BYVAL p AS LONG)
      IF p < 1 THEN p = 1
      IF p <= LEN(s) THEN PlyAscAt% = PLYCODE(s, p - 1)
    END FUNCTION

    ' The ASC statement: the character at a position, a position outside the string changing nothing
    FUNCTION PlyAscSet$(BYVAL s AS STRING, BYVAL p AS LONG, BYVAL c AS LONG)
      IF p < 1 OR p > LEN(s) THEN
        PlyAscSet$ = s
      ELSE
        PlyAscSet$ = PLYSUB$(s, 0, p - 1) + PLYCHAR$(c AND 255) + PLYSUB$(s, p, LEN(s) - p)
      END IF
    END FUNCTION

    ' DIR$: the entries of the directory a mask names that match it, one a call, the empty string after the last
    FUNCTION PlyDir$(BYVAL mask AS STRING, BYVAL start AS LONG)
      DIM i AS LONG, n AS LONG, entry AS STRING
      IF start THEN
        mask = PlyPath$(mask)
        i = PLYLAST(mask, "/")
        IF i < 0 THEN
          PLYGDIR$ = "."
        ELSEIF i = 0 THEN
          PLYGDIR$ = "/"
        ELSE
          PLYGDIR$ = PLYSUB$(mask, 0, i)
        END IF
        PLYGMASK$ = UCASE$(PLYSUB$(mask, i + 1, LEN(mask) - i - 1))
        PLYGNEXT& = 0
      END IF
      IF LEN(PLYGMASK$) = 0 THEN EXIT FUNCTION
      IF PLYEXISTS(PLYGDIR$) = 0 THEN EXIT FUNCTION
      n = PLYDIRCOUNT(PLYGDIR$)
      DO WHILE PLYGNEXT& < n
        entry = PLYDIRNAME$(PLYGDIR$, PLYGNEXT&)
        INCR PLYGNEXT&
        IF PlyMatches&(UCASE$(entry)) THEN
          PlyDir$ = entry
          EXIT FUNCTION
        END IF
      LOOP
    END FUNCTION

    ' Whether a name matches the mask of DIR$: * any run of characters, ? any one
    FUNCTION PlyMatches&(BYVAL nm AS STRING)
      DIM i AS LONG, k AS LONG, star AS LONG, back AS LONG, c AS LONG
      star = -1
      DO WHILE i < LEN(nm)
        IF k < LEN(PLYGMASK$) THEN c = PLYCODE(PLYGMASK$, k) ELSE c = -1
        IF c = 42 THEN
          star = k
          back = i
          INCR k
        ELSEIF c = 63 OR (c >= 0 AND c = PLYCODE(nm, i)) THEN
          INCR i
          INCR k
        ELSEIF star >= 0 THEN
          k = star + 1
          INCR back
          i = back
        ELSE
          EXIT FUNCTION
        END IF
      LOOP
      DO WHILE k < LEN(PLYGMASK$)
        IF PLYCODE(PLYGMASK$, k) <> 42 THEN EXIT FUNCTION
        INCR k
      LOOP
      PlyMatches& = -1
    END FUNCTION

    ' ENVIRON$: the value of a variable, empty where it is not set
    FUNCTION PlyEnviron$(BYVAL n AS STRING)
      IF PLYENVSET(n) THEN PlyEnviron$ = PLYENV$(n)
    END FUNCTION

    ' BIT SET (op 0), BIT RESET (1) and BIT TOGGLE (2) of an integer of a width, the value wrapped to it
    FUNCTION PlyBit&&(BYVAL v AS QUAD, BYVAL n AS LONG, BYVAL bits AS LONG, BYVAL signed AS LONG, BYVAL op AS LONG)
      DIM m AS QUAD, w AS QUAD
      IF n >= 0 AND n < bits THEN
        m = 1
        SHIFT LEFT m, n
        IF op = 0 THEN
          v = v OR m
        ELSEIF op = 1 THEN
          v = v AND NOT m
        ELSE
          v = v XOR m
        END IF
        IF bits < 64 THEN
          w = 1
          SHIFT LEFT w, bits
          v = v AND (w - 1)
          IF signed AND v >= w \ 2 THEN v = v - w
        END IF
      END IF
      PlyBit&& = v
    END FUNCTION

    ' MKDIR and RMDIR: the error a failure is
    SUB PlyMkdir(BYVAL p AS STRING)
      p = PlyPath$(p)
      PLYMAKEDIR p
      IF PLYIOSTATUS THEN PlyIoFailed p
    END SUB

    SUB PlyRmdir(BYVAL p AS STRING)
      p = PlyPath$(p)
      PLYREMOVEDIR p
      IF PLYIOSTATUS THEN
        PLYIOSTATUS = 0
        IF PLYEXISTS(p) THEN PlyError 75 ELSE PlyError 76
      END IF
    END SUB

    ' CHDIR: a directory that is not there is error 76
    SUB PlyChdir(BYVAL p AS STRING)
      p = PlyPath$(p)
      IF PLYEXISTS(p) = 0 THEN PlyError 76
      PLYGCWD$ = p
    END SUB
    """;

}
