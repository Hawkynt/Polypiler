' Div16%: integer division, which raises run-time error 11 for a zero divisor.
DECLARE FUNCTION Div16%(BYVAL a AS INTEGER, BYVAL b AS INTEGER)

FUNCTION Div16%(BYVAL a AS INTEGER, BYVAL b AS INTEGER)
  Div16% = a \ b
END FUNCTION
