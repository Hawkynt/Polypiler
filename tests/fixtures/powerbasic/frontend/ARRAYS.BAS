' arrays and records
TYPE Point
  x AS INTEGER
  y AS INTEGER
  tag AS STRING * 3
END TYPE
DIM a(5) AS INTEGER, m(1 TO 2, 1 TO 3) AS LONG, s$(2)
DIM p AS Point, q AS Point, pts(1 TO 2) AS Point
FOR i% = 0 TO 5 : a(i%) = i% * i% : NEXT
PRINT a(0); a(5); LBOUND(a); UBOUND(a)
FOR r% = 1 TO 2 : FOR c% = 1 TO 3 : m(r%, c%) = r% * 10 + c% : NEXT : NEXT
PRINT m(1, 1); m(2, 3); LBOUND(m, 2); UBOUND(m, 2)
s$(1) = "one" : PRINT "["; s$(0); "]"; s$(1)
p.x = 3 : p.y = 4 : p.tag = "abcd"
q = p : q.x = 9
PRINT p.x; p.y; p.tag; q.x; q.tag
pts(2) = p : pts(1).y = 7
PRINT pts(2).x; pts(1).y; "["; pts(1).tag; "]"
SWAP p, q : PRINT p.x; q.x
DIM d() AS INTEGER
REDIM d(3)
d(3) = 33 : PRINT UBOUND(d); d(3)
REDIM PRESERVE d(5) : PRINT UBOUND(d); d(3); d(5)
REDIM d(1 TO 2) : PRINT LBOUND(d); d(2)
ERASE a : PRINT a(5)
ERASE d : PRINT UBOUND(d)
ERASE s$ : PRINT "["; s$(1); "]"
k% = 4 : DIM e(k%) AS DOUBLE : e(4) = 1.5 : PRINT e(4)
