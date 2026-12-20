' Pointers: VARPTR, VARPTR32, AS type PTR, @p, @p[i], @p.field, BYVAL overrides, CODEPTR32
TYPE Pt
  X AS INTEGER
  Y AS INTEGER
END TYPE
DECLARE SUB Bump (v AS INTEGER)
DECLARE SUB Fill (r AS Pt)
DECLARE FUNCTION Twice% (v AS INTEGER)
DIM p AS INTEGER PTR, q AS Pt PTR, b AS BYTE PTR
DIM a%(1 TO 5), v AS Pt, g%(1 TO 3, 1 TO 4)
DIM s AS STRING * 3, d AS DOUBLE PTR
DIM n AS SHARED LONG
x% = 11
p = VARPTR32(x%)
PRINT @p;
@p = 42
PRINT x%
FOR i% = 1 TO 5
  a%(i%) = i% * 10
NEXT i%
p = VARPTR32(a%(1))
PRINT @p[0]; @p[2];
@p[4] = 99
PRINT a%(5)
v.X = 7
v.Y = -3
q = VARPTR32(v)
PRINT @q.X; @q.Y;
@q.Y = 33
PRINT v.Y
PRINT VARPTR(v.Y) - VARPTR(v)
w% = &H1234
b = VARPTR32(w%)
PRINT @b; @b[1]
gb& = VARPTR(g%(1, 1))
PRINT VARPTR(g%(2, 1)) - gb&; VARPTR(g%(1, 2)) - gb&; VARPTR(g%(3, 4)) - gb&
x% = 10
p = VARPTR32(x%)
CALL Bump(BYVAL p)
PRINT x%
CALL Bump(x%)
PRINT x%;
PRINT Twice%(x%) + x%
Fill v
b = VARPTR32(v)
PRINT v.X; v.Y; @b[2]
b = VARPTR32(s)
PRINT @b; "["; s; "]";
s = "ab"
PRINT @b[1]; @b[2]
n = 5
Show
z# = 1.5
d = VARPTR32(z#)
@d = @d * 4
PRINT z#
REDIM e%(1 TO 2, 10 TO 11)
e%(1, 10) = 11
e%(2, 10) = 12
e%(1, 11) = 21
e%(2, 11) = 22
REDIM PRESERVE e%(1 TO 2, 10 TO 13)
PRINT e%(1, 10); e%(2, 10); e%(1, 11); e%(2, 11); e%(1, 12); e%(2, 13)
c& = CODEPTR32(One)
GOSUB DWORD c&
PRINT "after"
c& = CODEPTR32(Tail)
GOTO DWORD c&
PRINT "never"
One:
PRINT "one"
RETURN
Tail:
PRINT "tail"
END

SUB Bump (v AS INTEGER)
  v = v + 1
END SUB

FUNCTION Twice% (v AS INTEGER)
  v = v * 2
  Twice% = v
END FUNCTION

SUB Fill (r AS Pt)
  r.X = 1
  r.Y = 2
END SUB

SUB Show
  DIM t AS LONG PTR
  t = VARPTR32(n)
  @t = @t + 1
  PRINT n
END SUB
