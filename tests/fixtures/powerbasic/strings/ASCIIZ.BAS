' ASCIIZ * n: a string up to its first NUL, of at most n - 1 characters
TYPE Rec
  Tag AS ASCIIZ * 8
  Num AS INTEGER
END TYPE
TYPE Four
  Tag AS ASCIIZ * 4
END TYPE
DIM z AS ASCIIZ * 6
DIM r AS Rec, q AS Rec
z = "HelloWorld"
PRINT z; LEN(z); SIZEOF(z)
z = "Hi"
PRINT z; LEN(z)
z = "ab" + CHR$(0) + "cd"
PRINT z; LEN(z)
z = ""
PRINT "["; z; "]"; LEN(z)
z = "12345"
PRINT z; LEN(z)
s$ = z + "!"
PRINT s$
r.Tag = "ABC"
r.Num = 42
PRINT r.Tag; LEN(r.Tag); SIZEOF(r.Tag); LEN(r); r.Num
Show z
PRINT z
OPEN "AZ.DAT" FOR BINARY AS #1
PUT #1, 1, r
GET #1, 1, q
PRINT q.Tag; LEN(q.Tag); q.Num
SEEK #1, 1
GET$ #1, 9, t$
FOR i% = 1 TO LEN(t$): PRINT ASC(MID$(t$, i%, 1)); : NEXT
PRINT
CLOSE #1
KILL "AZ.DAT"
IF z = "12345" THEN PRINT "equal"
z = "abc"
PRINT z
DIM w AS Four
OPEN "AZ.DAT" FOR BINARY AS #1
PUT$ #1, "WXYZ"
GET #1, 1, w
CLOSE #1
KILL "AZ.DAT"
PRINT w.Tag; LEN(w.Tag)
SUB Show (x AS STRING)
  PRINT "in:"; x; LEN(x)
  x = "changed"
END SUB
