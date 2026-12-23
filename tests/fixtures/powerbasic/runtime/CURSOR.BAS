' The cursor of a program whose output is no screen: CLS and LOCATE move it, POS and CSRLIN read it,
' TAB goes by it, and the colours, the width and the palette do nothing
CLS
PRINT "a";
PRINT POS(0); CSRLIN
LOCATE 5, 10
PRINT "b"; POS(0); CSRLIN
LOCATE , 3
PRINT POS(0); CSRLIN
FOR i = 1 TO 30
  PRINT i;
  PRINT CSRLIN
NEXT
PRINT "x" + CHR$(10) + "yz";
PRINT POS(0); CSRLIN
LOCATE 3, 20
PRINT TAB(5); "t"; POS(1)
LOCATE 2
PRINT "a", "b"; POS(0)
CLS
PRINT TAB(3); "q"; CSRLIN
COLOR 14, 1
WIDTH 80
PALETTE 1, 2
DELAY 0.01
SLEEP 0
PRINT "s"
SLEEP
PRINT "e"; INKEY$
