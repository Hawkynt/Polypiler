' keyboard input read from standard input: INPUT with and without a prompt, several fields, a field
' that spans to the next line, quoted fields, LINE INPUT, INPUT$ and INKEY$, and the end of the input
TYPE Rec
  nm AS STRING * 4
  n AS INTEGER
END TYPE
DIM r AS Rec, a%(2), f AS STRING * 3
INPUT "Name"; n$
PRINT "["; n$; "]"
INPUT "Age", age%
PRINT age%
INPUT x#, y&, s$
PRINT x#; y&; "["; s$; "]"
INPUT p, q
PRINT p; q
INPUT r.n, a%(1), f
PRINT r.n; a%(1); "["; f; "]"
LINE INPUT "Line: "; l$
PRINT "["; l$; "]"
LINE INPUT "Plain", l$
PRINT "["; l$; "]"
k$ = INPUT$(3)
PRINT "["; k$; "]"; ASC(INKEY$); "["; INKEY$; "]"
LINE INPUT l$
PRINT "["; l$; "]"
INPUT z%, z$
PRINT z%; "["; z$; "]"
LINE INPUT l$
PRINT "["; l$; "]"; LEN(INKEY$)
END
