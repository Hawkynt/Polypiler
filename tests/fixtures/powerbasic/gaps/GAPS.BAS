w% = 0
BIT SET w%, 3: BIT SET w%, 0: BIT RESET w%, 0
PRINT w%
BIT SET w%, 15
PRINT w%
BIT TOGGLE w%, 15
PRINT w%
BIT SET w%, 16
PRINT w%
BIT SET w%, 17
PRINT w%
b? = 0
BIT SET b?, 7
PRINT b?
l& = 0
BIT SET l&, 31
PRINT l&
BIT TOGGLE l&, 31
BIT SET l&, -1
PRINT l&
x$ = MKI$(100) + MKL$(70000) + MKI$(-1)
PRINT CVI(x$, 1); CVL(x$, 3); CVI(x$, 7); CVI(x$, 8); CVI(x$, 9); CVI(x$, 0)
DIM a$(1:3)
a$(3) = "c"
PRINT LBOUND(a$); UBOUND(a$); a$(3)
DIM HUGE h(0 TO 9) AS LONG
DIM DYNAMIC d(5)
DIM STATIC s(5)
h(9) = 7: d(5) = 8: s(5) = 9
PRINT h(9); d(5); s(5)
TYPE P
  a AS INTEGER
  b AS STRING * 2
  c AS SINGLE
END TYPE
DIM u AS P, v AS P
u.a = 1: u.b = "x": v.a = 1: v.b = "x"
PRINT u = v; u <> v
v.c = -0
PRINT u = v
v.b = "y"
PRINT u = v; u <> v
PRINT SIZEOF(u); SIZEOF(w%); SIZEOF(x$)
x% = 34
IF x% > = 34 THEN PRINT "ge"
IF x% < = 33 THEN PRINT "le" ELSE PRINT "not le"
IF x% < > 35 THEN PRINT "ne"
IF x% >= 35 OR x% <	> 34 THEN PRINT "no" ELSE PRINT "tab"
Max.X = 319
Max.Y = 199
Max = 5
PRINT Max.X + Max.Y; Max
Scr.Size.W% = 80
PRINT Scr.Size.W%
DIM VIRTUAL vv(1 TO 10) AS LONG
vv(10) = 10
PRINT vv(10)
DIM k(1 : 2, 0 TO 1) AS INTEGER
k(2, 1) = 21
PRINT k(2, 1); UBOUND(k, 1); LBOUND(k, 2)
