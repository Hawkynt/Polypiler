' Dbl: doubles every element of an array in place.
DECLARE SUB Dbl(v() AS INTEGER)

SUB Dbl(v() AS INTEGER)
  DIM i AS INTEGER
  FOR i = LBOUND(v) TO UBOUND(v)
    v(i) = v(i) * 2
  NEXT i
END SUB
