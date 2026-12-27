DIM i AS INTEGER, l AS LONG, q AS QUAD, s AS SINGLE, d AS DOUBLE, w AS WORD, s2$
OPEN "W.TXT" FOR OUTPUT AS #1
WRITE #1, "a,b", -5, 3000000000&&, 1.5!, 2.25#, 65535??
WRITE #1, 5 / 3
WRITE #1,
PRINT #1, "  plain field  ,  42 , "; CHR$(34); " q, x "; CHR$(34); " tail,7"
PRINT #1, "cr"; CHR$(13); "lf"
CLOSE #1
OPEN "W.TXT" FOR INPUT AS #1
INPUT #1, a$, i, q, s, d, w
PRINT a$; i; q; s; d; w
INPUT #1, d
PRINT d
LINE INPUT #1, b$
PRINT "["; b$; "]"
INPUT #1, a$, l, b$, l
PRINT "["; a$; "]"; l; "["; b$; "]"
LINE INPUT #1, b$
PRINT LEN(b$); b$
CLOSE
WRITE "x", 1
