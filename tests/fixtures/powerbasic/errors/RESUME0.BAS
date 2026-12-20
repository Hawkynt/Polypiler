ON ERROR GOTO H
d% = 0
x% = 10 \ d%
PRINT "x"; x%; ERR
END
H:
PRINT "h"; ERR
d% = 2
RESUME
