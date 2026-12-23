' Raise%: raises the run-time error its argument names.
DECLARE FUNCTION Raise%(BYVAL n AS INTEGER)

FUNCTION Raise%(BYVAL n AS INTEGER)
  ERROR n
  Raise% = n
END FUNCTION
