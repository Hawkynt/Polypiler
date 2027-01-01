' $ERROR checks: OVERFLOW, BOUNDS and STACK, each error handled and the program resumed after it
$STACK 1024
$ERROR OVERFLOW ON
$ERROR BOUNDS ON
$ERROR STACK ON
DECLARE SUB R(d%)
ON ERROR GOTO T
a% = 32767 : b% = a% + 1 : PRINT "i"; b%
l& = 2147483647 : m& = l& + 1 : PRINT "l"; m&
a& = 100000 : PRINT a& * a& : c& = a& * a& : PRINT "c"; c&
d??? = 100000 : e??? = d??? * d??? : PRINT e???
x% = 100 : y% = x% * 300 : PRINT "y"; y%
DIM v%(1 TO 3)
i% = 4 : v%(i%) = 1 : PRINT "after"
R 1
PRINT "back"
END
T:
PRINT "err"; ERR
RESUME NEXT
SUB R(d%)
  R d% + 1
END SUB
