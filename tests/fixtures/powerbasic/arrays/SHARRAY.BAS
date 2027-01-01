' STATIC dynamic arrays of a procedure and shared dynamic arrays of the main program
DIM g(1 TO 3) AS INTEGER
DIM i AS INTEGER
REDIM g(1 TO 3)
FOR i = 1 TO 3: g(i) = i * 10: NEXT i
Grow
PRINT "after Grow:"; UBOUND(g); g(1); g(4)
FOR i = 1 TO 3
  Tally i
NEXT i
ERASE g
REDIM g(2)
PRINT "again:"; LBOUND(g); UBOUND(g); g(2)
Twice
Twice
REDIM h(1 TO 2) AS LONG
h(1) = 7: h(2) = 8
Widen h()
PRINT "main:"; LBOUND(h); UBOUND(h); h(1); h(5)
Show
Keep
Keep
REDIM m(0, 0) AS INTEGER
Fill
PRINT "matrix:"; UBOUND(m, 1); UBOUND(m, 2); m(2, 3)

SUB Grow
  SHARED g() AS INTEGER
  REDIM PRESERVE g(1 TO 4)
  g(4) = 99
END SUB

SUB Tally (n AS INTEGER)
  STATIC t() AS LONG, calls AS INTEGER
  calls = calls + 1
  REDIM PRESERVE t(1 TO calls)
  t(calls) = n * n
  PRINT "tally"; calls; ":"; t(1); t(calls)
END SUB

SUB Twice
  STATIC w$()
  IF UBOUND(w$) < 0 THEN REDIM w$(2): w$(0) = "first" ELSE w$(0) = w$(0) + "+"
  PRINT w$(0); UBOUND(w$)
END SUB

SUB Widen (a() AS LONG)
  REDIM PRESERVE a(1 TO 5)
  a(5) = 55
END SUB

SUB Show
  SHARED h() AS LONG
  PRINT "shared:"; UBOUND(h); h(5)
END SUB

SUB Keep
  STATIC k() AS LONG
  Widen k()
  k(1) = k(1) + 1
  PRINT "kept:"; UBOUND(k); k(1); k(5)
END SUB

SUB Fill
  SHARED m() AS INTEGER
  REDIM m(1 TO 2, 1 TO 3)
  m(2, 3) = 23
END SUB
