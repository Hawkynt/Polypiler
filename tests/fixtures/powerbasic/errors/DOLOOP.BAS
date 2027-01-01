ON ERROR GOTO H
x# = 1
DO
  x# = x# + 1
  IF x# > 3 THEN ERROR 40
LOOP UNTIL x# > 5
PRINT "x"; x#
END
H:
PRINT "h"; ERR; x#
RESUME NEXT
