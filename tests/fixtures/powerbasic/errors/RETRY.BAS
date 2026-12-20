ON ERROR GOTO H
n% = 0
100 n% = n% + 1
110 IF n% < 3 THEN ERROR 30 + n%
PRINT "done"; n%; ERL
END
H:
PRINT "h"; ERR; ERL
RESUME 100
