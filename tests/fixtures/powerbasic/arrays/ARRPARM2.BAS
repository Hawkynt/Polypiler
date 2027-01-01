' arrays of records, shared arrays and STATIC arrays passed to procedures, an ERASE by the callee,
' a resize by the callee, and a function of an array in an expression
TYPE Pt
  x AS INTEGER
  y AS LONG
  n AS STRING * 3
END TYPE

DIM tally%(1 TO 3) AS SHARED INTEGER
DIM ps(2) AS Pt
ps(1).x = 4: ps(1).y = 70000: ps(1).n = "abcd"
Bump ps()
PRINT ps(0).x; ps(1).x; ps(1).y; ps(2).y; "["; ps(1).n; "]"

Count tally%(), 2
Count tally%(), 3
PRINT tally%(1); tally%(2); tally%(3); Sum%(tally%()) * 2

FOR k% = 1 TO 3
  PRINT Visits%;
NEXT
PRINT

REDIM d&(5)
d&(5) = 9
Wipe d&()
REDIM d&(1 TO 2)
PRINT d&(1); d&(2)
Deep d&(), 3
Deep d&(), 2
PRINT LBOUND(d&); UBOUND(d&); d&(UBOUND(d&))

DIM g$(1 TO 2, 1 TO 2)
Grid g$()
PRINT g$(1, 1); g$(2, 2); UBOUND(g$, 2)
END

SUB Bump(a() AS Pt)
  FOR i% = LBOUND(a) TO UBOUND(a)
    a(i%).x = a(i%).x + i%
    a(i%).y = a(i%).y * 2 + 1
  NEXT
END SUB

SUB Count(t%(), by%)
  FOR i% = 1 TO 3
    t%(i%) = t%(i%) + by% * i%
  NEXT
END SUB

FUNCTION Sum%(t%())
  s% = 0
  FOR i% = LBOUND(t%) TO UBOUND(t%): s% = s% + t%(i%): NEXT
  Sum% = s%
END FUNCTION

FUNCTION Visits%
  STATIC seen%(2)
  seen%(1) = seen%(1) + 1
  Visits% = seen%(1) * 10 + Sum%(seen%())
END FUNCTION

SUB Wipe(a&())
  ERASE a&
END SUB

SUB Deep(a&(), n%)
  IF n% = 0 THEN EXIT SUB
  REDIM PRESERVE a&(1 TO UBOUND(a&) + 1)
  a&(UBOUND(a&)) = n% * 100
END SUB

SUB Grid(g$())
  g$(1, 1) = "a": g$(2, 2) = "z"
END SUB
