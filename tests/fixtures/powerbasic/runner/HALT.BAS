' Halt%: returns its argument, but ends the whole program on 2.
DECLARE FUNCTION Halt%(BYVAL n AS INTEGER)

FUNCTION Halt%(BYVAL n AS INTEGER)
  IF n = 2 THEN SYSTEM
  Halt% = n
END FUNCTION
