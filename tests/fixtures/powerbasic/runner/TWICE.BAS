' Twice%: doubles its by-reference argument and returns 1.
DECLARE FUNCTION Twice%(x AS INTEGER)

FUNCTION Twice%(x AS INTEGER)
  x = x * 2
  Twice% = 1
END FUNCTION
