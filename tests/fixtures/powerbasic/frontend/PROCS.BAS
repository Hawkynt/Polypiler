' procedures and scope
DECLARE SUB Bump (x AS INTEGER)
DECLARE FUNCTION Twice% (BYVAL v AS INTEGER)
DIM SHARED total AS LONG
DIM local1 AS INTEGER
local1 = 5
Bump local1 : PRINT local1
CALL Bump(local1) : PRINT local1
Bump (local1) : PRINT local1
PRINT Twice%(21)
Accum 5 : Accum 7 : PRINT total
CALL Counter : Counter : Counter
DEF FNsq (z) = z * z
PRINT FNsq(4); FNsq(1.5)
PRINT Fact&(10)
PRINT Hyp#(3, 4)
SUB Bump (x AS INTEGER)
  x = x + 1
END SUB
FUNCTION Twice% (BYVAL v AS INTEGER)
  Twice% = v * 2
END FUNCTION
SUB Accum (v AS LONG)
  total = total + v
END SUB
SUB Counter
  STATIC calls AS INTEGER
  INCR calls
  PRINT "call"; calls
END SUB
FUNCTION Fact& (n AS LONG)
  IF n <= 1 THEN Fact& = 1 : EXIT FUNCTION
  Fact& = n * Fact&(n - 1)
END FUNCTION
FUNCTION Hyp# (a#, b#)
  Hyp# = SQR(a# * a# + b# * b#)
END FUNCTION
