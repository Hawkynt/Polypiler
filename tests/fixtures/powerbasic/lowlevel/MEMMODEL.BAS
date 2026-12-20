' FRE and the memory models: HUGE and VIRTUAL arrays, FRE(-11) of expanded memory
e1& = FRE(-11)
PRINT e1& > 0
DIM VIRTUAL v(1 TO 50000) AS LONG
e2& = FRE(-11)
PRINT e1& - e2& >= 200000
v(1) = 42
v(4097) = 4097
v(50000) = 50
PRINT v(1); v(4097); v(50000); LBOUND(v); UBOUND(v)
DIM VIRTUAL w(1 TO 2000) AS DOUBLE
PRINT e2& - FRE(-11) >= 16000
w(2000) = 2.5
PRINT w(2000)
DIM HUGE h(0 TO 99999) AS INTEGER
h(65535) = -3
h(99999) = 9
PRINT h(65535); h(99999); UBOUND(h)
ERASE h
PRINT UBOUND(h)
PRINT FRE(0); FRE(-1); FRE(-2); FRE("")
a$ = "kept"
PRINT FRE(a$); a$
END
