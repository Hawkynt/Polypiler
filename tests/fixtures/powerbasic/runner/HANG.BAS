' Hang%: never returns, which the time limit of the run ends.
DECLARE FUNCTION Hang%(BYVAL a AS INTEGER)

FUNCTION Hang%(BYVAL a AS INTEGER)
  DO
  LOOP
  Hang% = a
END FUNCTION
