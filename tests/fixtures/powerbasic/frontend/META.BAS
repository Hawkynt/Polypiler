' metastatements, equates and default types
$INCLUDE "META.BI"
%LIMIT = 3
$IF %LIMIT > 2
PRINT "big"
$ELSEIF %LIMIT = 2
PRINT "two"
$ELSE
PRINT "small"
$ENDIF
DEFINT A-C
DEFSTR S
a = 7.6 : s = "text"
PRINT a; s; %LIMIT * 2; Greet$("you")
x = 1 / 3 : PRINT x
REM a comment
PRINT "done" ' trailing comment
