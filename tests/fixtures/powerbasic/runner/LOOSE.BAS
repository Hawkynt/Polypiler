' Loose%: a DECLARE line without types, which the runner cannot check a signature against.
DECLARE FUNCTION Loose%(a, b)

FUNCTION Loose%(a, b)
  Loose% = a + b
END FUNCTION
