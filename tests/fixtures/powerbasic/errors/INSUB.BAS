DECLARE SUB Fail(n%)
ON ERROR GOTO H
PRINT "start"
Fail 3
PRINT "after"; ERR
END
H:
PRINT "h"; ERR
RESUME NEXT
SUB Fail(n%)
  PRINT "in"; n%
  ERROR 50 + n%
  PRINT "not here"
END SUB
