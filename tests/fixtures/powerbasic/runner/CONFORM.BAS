' add??? and div&: the operations of the runner conformance suite - DWORD addition, which wraps,
' and LONG integer division, which truncates toward zero and raises error 11 for a zero divisor.
DECLARE FUNCTION add???(BYVAL a AS DWORD, BYVAL b AS DWORD)
DECLARE FUNCTION div&(BYVAL a AS LONG, BYVAL b AS LONG)

FUNCTION add???(BYVAL a AS DWORD, BYVAL b AS DWORD)
  add??? = a + b
END FUNCTION

FUNCTION div&(BYVAL a AS LONG, BYVAL b AS LONG)
  div& = a \ b
END FUNCTION
