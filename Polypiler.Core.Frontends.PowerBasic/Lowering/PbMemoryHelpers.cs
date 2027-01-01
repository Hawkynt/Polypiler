namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The helpers of memory by segment and offset, written in PowerBASIC as <see cref="PbHelpers"/> are,
/// over <c>PLYMEM?</c>, the megabyte that stands in for DOS's, and <c>PLYGSEG&amp;</c>, the segment of
/// <c>DEF SEG</c>. The address of a segment and an offset is PB-Compiler's
/// (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, Ir/Passes/FarPointerFlattening.cs;
/// LGPL-3.0-or-later): both as unsigned words, segment * 16 + offset, wrapped to twenty address lines.
/// </summary>
internal static class PbMemoryHelpers {

  public const string Source = """

    FUNCTION PlyMemAt&(BYVAL s AS LONG, BYVAL o AS LONG)
      PlyMemAt& = ((s AND 65535) * 16 + (o AND 65535)) AND 1048575
    END FUNCTION

    ' the n bytes at segment s, offset o, as a string; the offset wraps within the segment
    FUNCTION PlyPeekAt$(BYVAL s AS LONG, BYVAL o AS LONG, BYVAL n AS LONG)
      DIM t AS STRING, i AS LONG
      FOR i = 0 TO n - 1
        t = t + CHR$(PLYMEM?(PlyMemAt&(s, o + i)))
      NEXT
      PlyPeekAt$ = t
    END FUNCTION

    SUB PlyPokeAt(BYVAL s AS LONG, BYVAL o AS LONG, BYVAL t AS STRING)
      DIM i AS LONG
      FOR i = 1 TO LEN(t)
        PLYMEM?(PlyMemAt&(s, o + i - 1)) = ASC(t, i)
      NEXT
    END SUB

    ' the segment of n new zeroed bytes, from &H4000 up to &H8000, else error 7
    FUNCTION PlyAlloc&(BYVAL n AS LONG)
      IF PLYGHEAP& = 0 THEN PLYGHEAP& = 16384
      PlyAlloc& = PLYGHEAP&
      PLYGHEAP& = PLYGHEAP& + (n + 15) \ 16
      IF PLYGHEAP& > 32768 THEN PlyError 7
    END FUNCTION

    ' FRE(-11): the bytes of expanded memory no VIRTUAL array holds, of the 32 MB LIM EMS 4.0 reaches
    FUNCTION PlyEmsFree&
      PlyEmsFree& = 33554432 - PLYGEMS&
    END FUNCTION

    ' a VIRTUAL array takes its n bytes of expanded memory in pages of 16 KB, else error 7
    SUB PlyEmsTake(BYVAL n AS LONG)
      n = ((n + 16383) \ 16384) * 16384
      IF PLYGEMS& + n > 33554432 THEN PlyError 7
      PLYGEMS& = PLYGEMS& + n
    END SUB

    ' ERASE and REDIM give back the pages of a VIRTUAL array's n bytes
    SUB PlyEmsGive(BYVAL n AS LONG)
      PLYGEMS& = PLYGEMS& - ((n + 16383) \ 16384) * 16384
    END SUB

    FUNCTION PlyPeek%(BYVAL o AS LONG)
      PlyPeek% = PLYMEM?(PlyMemAt&(PLYGSEG&, o))
    END FUNCTION

    SUB PlyPoke(BYVAL o AS LONG, BYVAL v AS LONG)
      PLYMEM?(PlyMemAt&(PLYGSEG&, o)) = v AND 255
    END SUB

    """;

}
