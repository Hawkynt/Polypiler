' EXIT FAR: out of every procedure called since EXIT FAR AT, past their handlers
DECLARE SUB Noisy (n%)
DECLARE SUB Outer ()
DECLARE SUB Guarded ()
EXIT FAR AT Unwound
Noisy 3
PRINT "not reached"
Unwound:
PRINT "unwound"; ERR
Outer
PRINT "back in main"
ON ERROR GOTO Handler
EXIT FAR AT Second
ERROR 5
PRINT "after the error"
Guarded
PRINT "not reached either"
Second:
PRINT "second"; ERR
END
Handler:
PRINT "handler"; ERR
RESUME NEXT

SUB Noisy (n%)
  IF n% = 0 THEN EXIT FAR
  Noisy n% - 1
  PRINT "after"; n%
END SUB

SUB Outer
  EXIT FAR AT Landed
  Guarded
  PRINT "not here"
Landed:
  PRINT "landed in Outer"
END SUB

SUB Guarded
  ON ERROR GOTO Trap
  EXIT FAR
  PRINT "no"
  EXIT SUB
Trap:
  PRINT "local handler"
  RESUME NEXT
END SUB
