' control flow, structured and jumping
DIM i AS INTEGER, n AS LONG
FOR i = 1 TO 3 : PRINT i; : NEXT i : PRINT
FOR i = 10 TO 1 STEP -4 : PRINT i; : NEXT : PRINT
FOR i = 1 TO 0 : PRINT "never" : NEXT : PRINT i
FOR n = 1 TO 10
  IF n = 3 THEN ITERATE FOR
  IF n > 5 THEN EXIT FOR
  PRINT n;
NEXT n : PRINT
n = 0
DO WHILE n < 3 : INCR n : LOOP : PRINT n
DO : DECR n : LOOP UNTIL n <= 0 : PRINT n
DO UNTIL n = 4 : n = n + 2 : LOOP : PRINT n
WHILE n > 0 : n = n - 3 : WEND : PRINT n
DO
  INCR n
  IF n = 2 THEN EXIT DO
LOOP
PRINT n
FOR i = 1 TO 6
  SELECT CASE i
    CASE 1 : PRINT "one";
    CASE 2, 3 : PRINT "two-three";
    CASE 4 TO 5 : PRINT "four-five";
    CASE ELSE : PRINT "else";
  END SELECT
  PRINT ",";
NEXT : PRINT
SELECT CASE "m"
  CASE IS < "c" : PRINT "low"
  CASE "a" TO "z" : PRINT "mid"
END SELECT
IF n = 2 THEN PRINT "two" ELSE PRINT "not two"
IF n = 1 THEN
  PRINT "one"
ELSEIF n = 2 THEN
  PRINT "elseif"
ELSE
  PRINT "else"
END IF
' jumps
n = 0
again:
INCR n
IF n < 3 THEN GOTO again
PRINT "after goto"; n
GOSUB sayhi : GOSUB sayhi
ON 2 GOSUB one, two, three
ON 5 GOSUB one, two
ON n GOTO one2, two2, three2
one2: PRINT "one2"
two2: PRINT "two2"
three2: PRINT "three2"
FOR i = 1 TO 3
  IF i = 2 THEN GOTO skip
  PRINT "i"; i;
skip:
NEXT : PRINT
IF n = 3 THEN
  PRINT "in if";
  EXIT IF
  PRINT "never";
END IF
PRINT
END
sayhi: PRINT "hi" : RETURN
one: PRINT "one" : RETURN
two: PRINT "two" : RETURN
three: PRINT "three" : RETURN
