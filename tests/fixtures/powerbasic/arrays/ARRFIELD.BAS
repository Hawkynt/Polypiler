' array fields of a TYPE: constant and variable subscripts, two dimensions, records as elements,
' copies, SWAP, and PUT and GET of the record
OPTION BASE 1
TYPE Cell
  k AS INTEGER
  s AS STRING * 2
END TYPE
TYPE Rec
  id AS LONG
  v(3) AS INTEGER
  m(0 TO 1, 2 TO 3) AS DOUBLE
  c(2) AS Cell
END TYPE
DIM a AS Rec, b AS Rec, t(1 TO 2) AS Rec
a.id = 7
FOR i% = 1 TO 3: a.v(i%) = i% * 11: NEXT
FOR i% = 0 TO 1
  FOR j% = 2 TO 3
    a.m(i%, j%) = i% + j% / 4
  NEXT
NEXT
a.c(1).k = 5: a.c(2).s = "xyz"
b = a
SWAP b.v(1), b.v(3)
b.v(2) = b.v(2) * 2
PRINT b.id; b.v(1); b.v(2); b.v(3); b.m(1, 3); b.c(1).k; "["; b.c(2).s; "]"; LEN(b)
t(2) = b
n% = 2
t(n%).c(n% - 1).k = t(n%).v(n%) + 1
PRINT t(2).c(1).k; t(1).v(3); t(2).m(0, n%)
OPEN "R.DAT" FOR RANDOM AS #1 LEN = LEN(a)
PUT #1, 1, b
GET #1, 1, a
CLOSE #1
PRINT a.v(1); a.v(3); a.m(1, 2); a.c(2).s
END
