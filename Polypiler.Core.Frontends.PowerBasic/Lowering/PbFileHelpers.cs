namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The helpers of the files and of the runtime's errors, written in PowerBASIC as <see cref="PbHelpers"/>
/// are. A program numbers its files 1 to 15; the helpers keep a table indexed by that number in the
/// arrays <c>PLYTMODE&amp;</c> (0 for a number that is not open, else the <see cref="Parsing.PbFileMode"/>),
/// <c>PLYTPATH$</c>, <c>PLYTDATA$</c>, <c>PLYTPOS&amp;</c>, <c>PLYTREC&amp;</c>, <c>PLYTCOL&amp;</c>,
/// <c>PLYTBASE&amp;</c> and <c>PLYTDIRTY&amp;</c>. A file read, or one of <c>RANDOM</c> or <c>BINARY</c>
/// access, is read whole into <c>PLYTDATA$</c> when it is opened, one character per byte, and written
/// back whole when it is closed if the program wrote to it; one written in sequence keeps only what it
/// has not yet appended to the host's file there, and <c>PLYTBASE&amp;</c> counts what it has, until a
/// <c>SEEK</c> moves it: from then on, <c>PLYTWHOLE&amp;</c> set, it is held whole as the others are. Besides
/// the IR's operations of <see cref="PbHelpers"/> they name the host's files: <c>PLYEXISTS(path)</c>,
/// <c>PLYLOAD$(path)</c>, the statements <c>PLYSAVE path, text</c>, <c>PLYAPPEND path, text</c> and
/// <c>PLYREMOVE path</c>, which set <c>PLYIOSTATUS</c> to the error a failure is, and
/// <c>PLYREPLACE$(s, old, new)</c>, <c>PLYLAST(s, needle)</c> and <c>PLYEXIT code</c>. The behaviour is
/// that of PB-Compiler's portable runtime (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e,
/// Runtime/Portable/PortableRuntime.Files.cs, PortableRuntime.Fields.cs and PortableRuntime.Text.cs;
/// LGPL-3.0-or-later): a line ends with a line feed, a position counts bytes from 0, an error the
/// program does not handle writes <c>Error n</c> and ends it with the exit code 3, and the error
/// numbers are PowerBASIC's.
/// </summary>
internal static class PbFileHelpers {

  public const string Source = """
    ' An error: thrown to a handler in a program that handles errors, else the end of the program
    SUB PlyError(BYVAL n AS LONG)
      PLYRAISE n
      PlyFatal n
    END SUB

    ' An error the program does not handle: the files closed, its number written, the program over
    SUB PlyFatal(BYVAL n AS LONG)
      PlyCloseAll
      PLYWRITE "Error" + PlyStrInt$(n) + " " + PLYCHAR$(10)
      PLYEXIT 3
    END SUB

    ' ERRCLEAR: ERR, and ERR cleared
    FUNCTION PlyErrClear%()
      PlyErrClear% = PLYERR
      PLYERR = 0
    END FUNCTION

    ' The error of a host operation that failed: 53 for a file that is not there is 76 when its
    ' directory is not there either
    SUB PlyIoFailed(BYVAL p AS STRING)
      DIM code AS LONG, slash AS LONG
      code = PLYIOSTATUS
      PLYIOSTATUS = 0
      IF code = 53 THEN
        slash = PLYLAST(p, "/")
        IF slash > 0 THEN
          IF PLYEXISTS(PLYSUB$(p, 0, slash)) = 0 THEN code = 76
        END IF
      END IF
      PlyError code
    END SUB

    ' A DOS path as the host's: a backslash is a slash
    FUNCTION PlyPath$(BYVAL p AS STRING)
      p = PLYREPLACE$(p, "\", "/")
      ' a relative path is in the directory CHDIR went to
      IF LEN(PLYGCWD$) > 0 AND LEN(p) > 0 THEN
        IF PLYCODE(p, 0) <> 47 THEN p = PLYGCWD$ + "/" + p
      END IF
      PlyPath$ = p
    END FUNCTION

    ' The number of a file that is open, else error 52
    FUNCTION PlyFile&(BYVAL n AS LONG)
      IF n < 1 OR n > 15 THEN
        PlyError 52
      ELSEIF PLYTMODE&(n) = 0 THEN
        PlyError 52
      END IF
      PlyFile& = n
    END FUNCTION

    ' Whether a mode writes in sequence: OUTPUT or APPEND
    FUNCTION PlySequential&(BYVAL m AS LONG)
      IF m = 2 OR m = 3 THEN PlySequential& = -1
    END FUNCTION

    SUB PlyOpen(BYVAL n AS LONG, BYVAL p AS STRING, BYVAL m AS LONG, BYVAL size AS LONG)
      DIM d AS STRING
      IF n < 1 OR n > 15 THEN PlyError 52
      IF PLYTMODE&(n) <> 0 THEN PlyError 55
      p = PlyPath$(p)
      PLYTBASE&(n) = 0
      IF m = 1 THEN
        d = PLYLOAD$(p)
      ELSEIF m = 2 THEN
        PLYSAVE p, ""
      ELSEIF PLYEXISTS(p) THEN
        d = PLYLOAD$(p)
        IF m = 3 THEN
          PLYTBASE&(n) = LEN(d)
          d = ""
        END IF
      ELSE
        PLYSAVE p, ""
      END IF
      IF PLYIOSTATUS THEN PlyIoFailed p
      IF m = 4 AND size <= 0 THEN size = 128
      PLYTMODE&(n) = m
      PLYTPATH$(n) = p
      PLYTDATA$(n) = d
      PLYTPOS&(n) = 0
      PLYTREC&(n) = size
      PLYTLAST&(n) = 0
      PLYTCOL&(n) = 0
      PLYTDIRTY&(n) = 0
      PLYTWHOLE&(n) = PlySequential&(m) = 0
      PLYTFIELD$(n) = ""
      PLYTFEND&(n) = 0
    END SUB

    ' What a file has not yet given the host, given it
    SUB PlyStore(BYVAL n AS LONG)
      IF PLYTWHOLE&(n) = 0 THEN
        IF LEN(PLYTDATA$(n)) > 0 THEN
          PLYAPPEND PLYTPATH$(n), PLYTDATA$(n)
          PLYTBASE&(n) = PLYTBASE&(n) + LEN(PLYTDATA$(n))
          PLYTDATA$(n) = ""
        END IF
      ELSEIF PLYTDIRTY&(n) THEN
        PLYSAVE PLYTPATH$(n), PLYTDATA$(n)
        PLYTDIRTY&(n) = 0
      END IF
      IF PLYIOSTATUS THEN PlyIoFailed PLYTPATH$(n)
    END SUB

    ' CLOSE of a number that is not open does nothing
    SUB PlyClose(BYVAL n AS LONG)
      IF n < 1 OR n > 15 THEN EXIT SUB
      IF PLYTMODE&(n) = 0 THEN EXIT SUB
      PLYTMODE&(n) = 0
      PlyStore n
      PLYTDATA$(n) = ""
    END SUB

    SUB PlyCloseAll
      DIM n AS LONG
      FOR n = 1 TO 15
        PlyClose n
      NEXT n
    END SUB

    FUNCTION PlyFreeFile%
      DIM n AS LONG
      FOR n = 1 TO 15
        IF PLYTMODE&(n) = 0 THEN
          PlyFreeFile% = n
          EXIT FUNCTION
        END IF
      NEXT n
      PlyError 67
    END FUNCTION

    ' Bytes written where the file is: appended to a file written in sequence, else over what is
    ' there; a file opened for INPUT takes none, as a write the host refuses writes nothing
    SUB PlyFPut(BYVAL n AS LONG, BYVAL s AS STRING)
      DIM d AS STRING, p AS LONG
      IF PLYTMODE&(n) = 1 THEN EXIT SUB
      IF PLYTWHOLE&(n) = 0 THEN
        PLYTDATA$(n) = PLYTDATA$(n) + s
        IF LEN(PLYTDATA$(n)) >= 8192 THEN PlyStore n
        EXIT SUB
      END IF
      d = PLYTDATA$(n)
      p = PLYTPOS&(n)
      IF p > LEN(d) THEN d = d + STRING$(p - LEN(d), 0)
      IF p + LEN(s) >= LEN(d) THEN
        d = PLYSUB$(d, 0, p) + s
      ELSE
        d = PLYSUB$(d, 0, p) + s + PLYSUB$(d, p + LEN(s), LEN(d) - p - LEN(s))
      END IF
      PLYTDATA$(n) = d
      PLYTPOS&(n) = p + LEN(s)
      PLYTDIRTY&(n) = -1
    END SUB

    ' PRINT # and WRITE #: text, and the column a comma and TAB move to
    SUB PlyFOut(BYVAL n AS LONG, BYVAL s AS STRING)
      DIM p AS LONG
      n = PlyFile&(n)
      PlyFPut n, s
      p = PLYLAST(s, PLYCHAR$(10))
      IF p >= 0 THEN PLYTCOL&(n) = LEN(s) - p - 1 ELSE PLYTCOL&(n) = PLYTCOL&(n) + LEN(s)
    END SUB

    SUB PlyFLine(BYVAL n AS LONG)
      PlyFOut n, PLYCHAR$(13) + PLYCHAR$(10)
    END SUB

    SUB PlyFZone(BYVAL n AS LONG)
      n = PlyFile&(n)
      PlyFOut n, SPACE$(14 - PLYTCOL&(n) MOD 14)
    END SUB

    SUB PlyFTab(BYVAL n AS LONG, BYVAL c AS LONG)
      n = PlyFile&(n)
      IF c < 1 THEN c = 1
      IF PLYTCOL&(n) > c - 1 THEN PlyFLine n
      PlyFOut n, SPACE$(c - 1 - PLYTCOL&(n))
    END SUB

    ' INPUT #'s field, or LINE INPUT #'s line, as PowerBASIC 3.50 reads them (#3993). A line ends at a
    ' carriage return, which takes a line feed right after it along; a line feed anywhere else is part of
    ' the line. The keyboard - standard input, the file 0 - also ends a line at a line feed, and keeps at
    ' most 252 characters of it, dropping the rest. A field skips the blanks, tabs and line feeds before
    ' it, of the keyboard no line feed, which ends an empty line there. One that opens with a quote runs to
    ' the closing quote, across line ends but for the keyboard's, and takes the blanks and then the comma
    ' or the line end after it along; whatever else follows is the next field. One without
    ' quotes runs to a comma or the end of its line, drops its tabs and line feeds and keeps its trailing
    ' blanks. A file at its end is error 62, and one written in sequence is always at its end for reading.
    FUNCTION PlyFField$(BYVAL n AS LONG, BYVAL whole AS LONG)
      DIM d AS STRING, t AS STRING, p AS LONG, size AS LONG, c AS LONG
      IF n = 0 THEN
        ' standard input at its end gives an empty field
        IF PlyStdin& = 0 THEN EXIT FUNCTION
      ELSEIF n = 16 THEN
        ' and so does the line of a keyboard INPUT
        IF PLYTPOS&(16) >= LEN(PLYTDATA$(16)) THEN EXIT FUNCTION
      ELSE
        n = PlyFile&(n)
        IF PlySequential&(PLYTMODE&(n)) THEN PlyError 62
      END IF
      d = PLYTDATA$(n)
      p = PLYTPOS&(n)
      size = LEN(d)
      IF p >= size THEN PlyError 62
      IF whole THEN
        DO WHILE p < size
          c = PLYCODE(d, p)
          INCR p
          IF c = 13 OR (c = 10 AND n = 0) THEN EXIT DO
          IF n <> 0 OR LEN(t) < 252 THEN t = t + PLYCHAR$(c)
        LOOP
      ELSE
        DO WHILE p < size
          c = PLYCODE(d, p)
          IF c <> 32 AND c <> 9 AND (c <> 10 OR n = 0) THEN EXIT DO
          INCR p
        LOOP
        ' a blank here is the end of the file, so a quote is one still to read
        IF c = 34 THEN
          INCR p
          DO WHILE p < size
            c = PLYCODE(d, p)
            INCR p
            IF c = 34 OR (n = 0 AND (c = 10 OR c = 13)) THEN EXIT DO
            t = t + PLYCHAR$(c)
          LOOP
          IF c = 34 THEN
            DO WHILE p < size
              c = PLYCODE(d, p)
              IF c <> 32 AND c <> 9 THEN EXIT DO
              INCR p
            LOOP
            IF p < size THEN
              c = PLYCODE(d, p)
              IF c = 44 OR c = 13 OR (c = 10 AND n = 0) THEN INCR p
            END IF
          END IF
        ELSE
          DO WHILE p < size
            c = PLYCODE(d, p)
            INCR p
            IF c = 44 OR c = 13 OR (c = 10 AND n = 0) THEN EXIT DO
            IF c <> 9 AND c <> 10 THEN t = t + PLYCHAR$(c)
          LOOP
        END IF
      END IF
      ' a carriage return takes the line feed after it along
      IF c = 13 AND p < size THEN
        IF PLYCODE(d, p) = 10 THEN INCR p
      END IF
      PLYTPOS&(n) = p
      PlyFField$ = t
    END FUNCTION

    ' INPUT of the keyboard: one line, read as LINE INPUT reads it, as the file 16 its variables are read
    ' from; a field the line does not have is empty, one past the last variable dropped (#4107)
    SUB PlyKeyLine
      PLYTDATA$(16) = PlyFField$(0, 1)
      PLYTPOS&(16) = 0
    END SUB

    ' Standard input as the file 0, read whole on its first use; what is left of it
    FUNCTION PlyStdin&()
      IF PLYTMODE&(0) = 0 THEN
        PLYTDATA$(0) = PLYINPUT$()
        PLYTMODE&(0) = 1
      END IF
      PlyStdin& = LEN(PLYTDATA$(0)) - PLYTPOS&(0)
    END FUNCTION

    ' INPUT$(n) of the keyboard: n characters of standard input, fewer at its end; INKEY$ is INPUT$(1)
    FUNCTION PlyKeys$(BYVAL n AS LONG)
      DIM t AS STRING, take AS LONG
      DO WHILE n > 0
        take = PlyStdin&
        IF take = 0 THEN EXIT DO
        IF take > n THEN take = n
        t = t + PLYSUB$(PLYTDATA$(0), PLYTPOS&(0), take)
        PLYTPOS&(0) = PLYTPOS&(0) + take
        n = n - take
      LOOP
      PlyKeys$ = t
    END FUNCTION

    ' A number of INPUT #: its field read as VAL reads it
    FUNCTION PlyFNumber#(BYVAL n AS LONG)
      PlyFNumber# = PlyVal#(PlyFField$(n, 0))
    END FUNCTION

    ' EOF: true once every byte has been read; of a file written in sequence error 54
    FUNCTION PlyEof%(BYVAL n AS LONG)
      n = PlyFile&(n)
      IF PlySequential&(PLYTMODE&(n)) THEN
        PlyError 54
      ELSEIF PLYTPOS&(n) >= LEN(PLYTDATA$(n)) THEN
        PlyEof% = -1
      END IF
    END FUNCTION

    FUNCTION PlyLof&(BYVAL n AS LONG)
      n = PlyFile&(n)
      PlyLof& = PLYTBASE&(n) + LEN(PLYTDATA$(n))
    END FUNCTION

    ' SEEK(n): where the file is, in bytes from 0; a RANDOM file at the number of its next record, a
    ' file written in sequence at its end unless a SEEK moved it
    FUNCTION PlySeekAt&(BYVAL n AS LONG)
      n = PlyFile&(n)
      IF PLYTMODE&(n) = 4 THEN
        PlySeekAt& = PLYTPOS&(n) \ PLYTREC&(n) + 1
      ELSEIF PLYTWHOLE&(n) = 0 THEN
        PlySeekAt& = PLYTBASE&(n) + LEN(PLYTDATA$(n))
      ELSE
        PlySeekAt& = PLYTPOS&(n)
      END IF
    END FUNCTION

    ' LOC(n): where the file is, in bytes from 0; of a RANDOM file the number of the record last read or
    ' written, of a file read in sequence the 128-byte blocks read, of a file written in sequence 0
    FUNCTION PlyLoc&(BYVAL n AS LONG)
      DIM m AS LONG
      n = PlyFile&(n)
      m = PLYTMODE&(n)
      IF m = 4 THEN
        PlyLoc& = PLYTLAST&(n)
      ELSEIF m = 1 THEN
        PlyLoc& = PLYTPOS&(n) \ 128
      ELSEIF PlySequential&(m) = 0 THEN
        PlyLoc& = PLYTPOS&(n)
      END IF
    END FUNCTION

    ' SEEK #n, position: a position below 0, or below the first record of a RANDOM file, is error 63
    ' and the file stays where it is; a RANDOM file goes to the start of that record. A file written in
    ' sequence is held whole once it leaves its end, and what is written then goes over what is there
    SUB PlySeek(BYVAL n AS LONG, BYVAL p AS LONG)
      n = PlyFile&(n)
      IF p < 0 THEN PlyError 63
      IF PLYTMODE&(n) = 4 THEN
        IF p < 1 THEN PlyError 63
        PLYTPOS&(n) = (p - 1) * PLYTREC&(n)
        EXIT SUB
      END IF
      IF PLYTWHOLE&(n) = 0 THEN
        IF p = PLYTBASE&(n) + LEN(PLYTDATA$(n)) THEN EXIT SUB
        PlyStore n
        PLYTDATA$(n) = PLYLOAD$(PLYTPATH$(n))
        IF PLYIOSTATUS THEN PlyIoFailed PLYTPATH$(n)
        PLYTBASE&(n) = 0
        PLYTWHOLE&(n) = -1
      END IF
      PLYTPOS&(n) = p
    END SUB

    ' SETEOF: a file of RANDOM or BINARY access ends where the program is in it, cut or padded with zeros
    SUB PlySetEof(BYVAL n AS LONG)
      n = PlyFile&(n)
      IF PlySequential&(PLYTMODE&(n)) THEN EXIT SUB
      IF PLYTPOS&(n) < LEN(PLYTDATA$(n)) THEN
        PLYTDATA$(n) = LEFT$(PLYTDATA$(n), PLYTPOS&(n))
      ELSE
        PLYTDATA$(n) = PLYTDATA$(n) + STRING$(PLYTPOS&(n) - LEN(PLYTDATA$(n)), 0)
      END IF
      PLYTDIRTY&(n) = 1
    END SUB

    ' GET and PUT at a position: of a BINARY file a byte from 0, as SEEK counts it, of a RANDOM file a
    ' record from 1, of any other a value of its size from 1; below the first is error 63, and the
    ' smallest LONG, the position of a GET or PUT that names none, leaves the file where it is
    SUB PlyRecord(BYVAL n AS LONG, BYVAL record AS LONG, BYVAL size AS LONG)
      DIM m AS LONG
      IF record = -2147483647 - 1 THEN EXIT SUB
      m = PLYTMODE&(n)
      IF m = 5 THEN
        IF record < 0 THEN PlyError 63
        PLYTPOS&(n) = record
        EXIT SUB
      END IF
      IF record < 1 THEN PlyError 63
      IF m = 4 THEN
        PLYTPOS&(n) = (record - 1) * PLYTREC&(n)
      ELSE
        PLYTPOS&(n) = (record - 1) * size
      END IF
    END SUB

    SUB PlyPut(BYVAL n AS LONG, BYVAL record AS LONG, BYVAL s AS STRING)
      n = PlyFile&(n)
      PlyRecord n, record, LEN(s)
      PlyNextRecord n
      PlyFPut n, s
      PlyAtRecord n
    END SUB

    ' A RANDOM file's GET and PUT: the record they reach is the one LOC names
    SUB PlyNextRecord(BYVAL n AS LONG)
      IF PLYTMODE&(n) = 4 THEN PLYTLAST&(n) = PLYTPOS&(n) \ PLYTREC&(n) + 1
    END SUB

    ' and the file is at the start of the record after it, whatever the size of the value
    SUB PlyAtRecord(BYVAL n AS LONG)
      IF PLYTMODE&(n) = 4 THEN PLYTPOS&(n) = PLYTLAST&(n) * PLYTREC&(n)
    END SUB

    ' GET$ and INPUT$: up to that many bytes, fewer at the end of the file; a count below 0 is error 15
    FUNCTION PlyBytes$(BYVAL n AS LONG, BYVAL count AS LONG)
      DIM d AS STRING, p AS LONG
      n = PlyFile&(n)
      IF count < 0 THEN PlyError 15
      IF PlySequential&(PLYTMODE&(n)) THEN EXIT FUNCTION
      d = PLYTDATA$(n)
      p = PLYTPOS&(n)
      IF p >= LEN(d) THEN EXIT FUNCTION
      IF count > LEN(d) - p THEN count = LEN(d) - p
      PlyBytes$ = PLYSUB$(d, p, count)
      PLYTPOS&(n) = p + count
    END FUNCTION

    ' INPUT$(count, #n): that many bytes of a file read in sequence, checked before any is read: of a
    ' BINARY file error 54, of a RANDOM file 62, a count below 0 error 5 and one past the longest string
    ' 15, the file staying where it is; past the end of the file error 62, the file at its end
    FUNCTION PlyFInput$(BYVAL n AS LONG, BYVAL count AS LONG, BYVAL limit AS LONG)
      DIM m AS LONG
      n = PlyFile&(n)
      m = PLYTMODE&(n)
      IF m = 5 THEN PlyError 54
      IF m = 4 THEN PlyError 62
      IF count < 0 THEN PlyError 5
      IF count > limit THEN PlyError 15
      IF m = 1 AND count > LEN(PLYTDATA$(n)) - PLYTPOS&(n) THEN
        PLYTPOS&(n) = LEN(PLYTDATA$(n))
        PlyError 62
      END IF
      PlyFInput$ = PlyBytes$(n, count)
    END FUNCTION

    ' GET: the bytes of a value of a size, zeros past the end of the file
    FUNCTION PlyGet$(BYVAL n AS LONG, BYVAL record AS LONG, BYVAL size AS LONG)
      DIM t AS STRING
      n = PlyFile&(n)
      PlyRecord n, record, size
      PlyNextRecord n
      t = PlyBytes$(n, size)
      PlyAtRecord n
      IF LEN(t) < size THEN t = t + STRING$(size - LEN(t), 0)
      PlyGet$ = t
    END FUNCTION

    ' FIELD: a window of a width on the record of a file, after the windows before it in the statement;
    ' PLYTFIELD$ keeps each window as the number of its variable, its offset and its width; the variable
    ' is a blank string of the width; a window past the end of the record is error 50, the windows
    ' before it in the statement kept
    FUNCTION PlyFieldAdd$(BYVAL n AS LONG, BYVAL size AS LONG, BYVAL id AS LONG, BYVAL first AS LONG)
      n = PlyFile&(n)
      IF size < 0 OR size > 32767 THEN PlyError 5
      IF first THEN PLYTFEND&(n) = 0
      IF PLYTFEND&(n) + size > PLYTREC&(n) THEN PlyError 50
      PLYTFIELD$(n) = PLYTFIELD$(n) + MKL$(id) + MKL$(PLYTFEND&(n)) + MKL$(size)
      PLYTFEND&(n) = PLYTFEND&(n) + size
      PlyFieldAdd$ = SPACE$(size)
    END FUNCTION

    ' The window of a FIELD variable: its offset times 65536 plus its width, the last FIELD of the
    ' variable counting; -1 for none
    FUNCTION PlyFieldAt&(BYVAL n AS LONG, BYVAL id AS LONG)
      DIM t AS STRING, i AS LONG, o AS LONG, w AS LONG
      t = PLYTFIELD$(n)
      PlyFieldAt& = -1
      FOR i = LEN(t) - 11 TO 1 STEP -12
        IF CVL(t, i) = id THEN
          o = CVL(t, i + 4)
          w = CVL(t, i + 8)
          IF w > 0 THEN PlyFieldAt& = o * 65536 + w
          EXIT FUNCTION
        END IF
      NEXT
    END FUNCTION

    ' A bare GET: one record of the file's length, zeros past the end of the file
    FUNCTION PlyFieldRead$(BYVAL n AS LONG, BYVAL record AS LONG)
      n = PlyFile&(n)
      PlyFieldRead$ = PlyGet$(n, record, PLYTREC&(n))
    END FUNCTION

    ' A bare PUT starts from a blank record of the file's length
    FUNCTION PlyFieldBlank$(BYVAL n AS LONG)
      PlyFieldBlank$ = SPACE$(PLYTREC&(PlyFile&(n)))
    END FUNCTION

    ' A bare GET: a FIELD variable's window out of the record, or the variable as it was
    FUNCTION PlyFieldGet$(BYVAL n AS LONG, BYVAL id AS LONG, BYVAL record AS STRING, BYVAL old AS STRING)
      DIM win AS LONG
      win = PlyFieldAt&(PlyFile&(n), id)
      IF win < 0 THEN
        PlyFieldGet$ = old
      ELSE
        PlyFieldGet$ = MID$(record, win \ 65536 + 1, win AND 65535)
      END IF
    END FUNCTION

    ' A bare PUT: a FIELD variable into its window of the record, cut at the window
    FUNCTION PlyFieldPut$(BYVAL n AS LONG, BYVAL id AS LONG, BYVAL record AS STRING, BYVAL v AS STRING)
      DIM win AS LONG, w AS LONG
      win = PlyFieldAt&(PlyFile&(n), id)
      IF win >= 0 THEN
        w = win AND 65535
        IF LEN(v) < w THEN w = LEN(v)
        IF w > 0 THEN MID$(record, win \ 65536 + 1, w) = v
      END IF
      PlyFieldPut$ = record
    END FUNCTION

    SUB PlyKill(BYVAL p AS STRING)
      p = PlyPath$(p)
      PLYREMOVE p
      IF PLYIOSTATUS THEN PlyIoFailed p
    END SUB

    ' NAME: the file under its new name, as a rename replaces a file the name is taken by
    SUB PlyName(BYVAL a AS STRING, BYVAL b AS STRING)
      DIM d AS STRING
      a = PlyPath$(a)
      b = PlyPath$(b)
      d = PLYLOAD$(a)
      IF PLYIOSTATUS THEN PlyIoFailed a
      IF a = b THEN EXIT SUB
      PLYSAVE b, d
      IF PLYIOSTATUS THEN PlyIoFailed b
      PLYREMOVE a
      IF PLYIOSTATUS THEN PlyIoFailed a
    END SUB

    ' MKI$ and the like: the bytes of an integer, the lowest first
    FUNCTION PlyMk$(BYVAL v AS QUAD, BYVAL size AS LONG)
      DIM r AS STRING, i AS LONG, low AS QUAD
      FOR i = 1 TO size
        low = v AND 255
        r = r + PLYCHAR$(low)
        v = (v - low) \ 256
      NEXT i
      PlyMk$ = r
    END FUNCTION

    ' CVI and the like: the integer of up to four bytes from a position, the lowest first, zeros
    ' for those past the end; a signed one reads the top bit as the sign
    FUNCTION PlyCv&&(BYVAL s AS STRING, BYVAL at AS LONG, BYVAL size AS LONG, BYVAL signed AS LONG)
      DIM r AS QUAD, i AS LONG
      FOR i = at + size - 1 TO at STEP -1
        r = r * 256
        IF i < LEN(s) THEN r = r + PLYCODE(s, i)
      NEXT i
      IF signed THEN
        IF size = 1 AND r >= 128 THEN r = r - 256
        IF size = 2 AND r >= 32768 THEN r = r - 65536
        IF size = 4 AND r >= 2147483648 THEN r = r - 4294967296
      END IF
      PlyCv&& = r
    END FUNCTION

    FUNCTION PlyOffset&(BYVAL n AS LONG)
      IF n > 1 THEN PlyOffset& = n - 1
    END FUNCTION

    FUNCTION PlyCvq&&(BYVAL s AS STRING, BYVAL at AS LONG)
      PlyCvq&& = PlyCv&&(s, at + 4, 4, -1) * 4294967296 + PlyCv&&(s, at, 4, 0)
    END FUNCTION

    ' MKE$ (#4088): the ten bytes of the x87 extended real a double's bits widen to exactly - the 64-bit
    ' significand with its integer bit, the lowest byte first, then the sign and the 15-bit exponent, biased
    ' by 16383; a subnormal double is normalised, an infinity or a NaN has exponent 32767, and a NaN is quiet
    FUNCTION PlyMkE$(BYVAL b AS QUAD)
      DIM sign AS QUAD, e AS QUAD, m AS QUAD, t AS QUAD, hi AS QUAD
      IF b < 0 THEN
        sign = 32768
        b = b + 9223372036854775807 + 1
      END IF
      e = b \ 4503599627370496
      m = b - e * 4503599627370496
      IF e = 0 AND m = 0 THEN
        PlyMkE$ = STRING$(8, 0) + PlyMk$(sign, 2)
        EXIT FUNCTION
      END IF
      IF e = 0 THEN
        e = 1
        DO WHILE m < 4503599627370496
          m = m * 2
          DECR e
        LOOP
        m = m - 4503599627370496
      END IF
      IF e = 2047 THEN
        e = 32767
        IF m <> 0 THEN m = m OR 2251799813685248
      ELSE
        e = e + 15360
      END IF
      t = m * 2048
      hi = t \ 4294967296
      PlyMkE$ = PlyMk$(t - hi * 4294967296, 4) + PlyMk$(hi + 2147483648, 4) + PlyMk$(sign + e, 2)
    END FUNCTION

    ' CVE (#4088): the bits of the double nearest the x87 extended real of ten bytes from a position, rounded
    ' once, ties to even, subnormals too; fewer than ten bytes are error 5. A NaN keeps its sign and the upper
    ' bits of its payload and is quiet; a significand without its integer bit under an exponent above zero is no
    ' number to the x87, which gives its default NaN.
    FUNCTION PlyCvE&&(BYVAL s AS STRING, BYVAL at AS LONG)
      DIM lo AS QUAD, hi AS QUAD, e AS QUAD, m AS QUAD, r AS QUAD, odd AS QUAD, n AS LONG
      IF LEN(s) - at < 10 THEN PlyError 5
      lo = PlyCv&&(s, at, 4, 0)
      hi = PlyCv&&(s, at + 4, 4, 0)
      e = PlyCv&&(s, at + 8, 2, 0)
      n = e >= 32768
      IF n THEN e = e - 32768
      ' the upper 53 bits of the significand, and the 11 below them
      r = lo AND 2047
      m = hi * 2097152 + (lo - r) \ 2048
      IF e > 0 AND hi < 2147483648 THEN
        m = 9221120237041090560
        n = -1
      ELSEIF e = 32767 THEN
        IF m <> 4503599627370496 OR r <> 0 THEN m = m OR 2251799813685248
        m = m + 9214364837600034816
      ELSE
        e = e - 15361
        IF e < -64 THEN e = -64
        ' a subnormal has fewer bits: the lowest of r stands for every bit shifted out below it
        DO WHILE e < 0
          odd = m AND 1
          r = ((r - (r AND 1)) \ 2 OR (r AND 1)) + odd * 1024
          m = (m - odd) \ 2
          INCR e
        LOOP
        IF r > 1024 OR (r = 1024 AND (m AND 1) = 1) THEN INCR m
        IF e >= 2046 THEN m = 9218868437227405312 ELSE m = m + e * 4503599627370496
      END IF
      IF n THEN m = m - 9223372036854775807 - 1
      PlyCvE&& = m
    END FUNCTION
    """;

}
