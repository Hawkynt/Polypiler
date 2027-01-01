' SEQ.BAS without the EOF of the file opened FOR APPEND, which is error 54 (#4104)
OPEN "A.TXT" FOR OUTPUT AS #1
PRINT #1, "x", 1, -2.5
PRINT #1, "ab"; TAB(6); "c"; SPC(2); "d";
PRINT #1, 7
PRINT#1, "tab"; TAB(2); "z"
PRINT #1,
CLOSE 1
OPEN "A.TXT" FOR APPEND AS 1
PRINT #1, "more"
PRINT LOF(1); LOC(1); SEEK(1)
CLOSE
OPEN "A.TXT" FOR INPUT AS #2
DO UNTIL EOF(2)
  LINE INPUT #2, s$
  PRINT "["; s$; "]"
LOOP
PRINT LOF(2); LOC(2)
CLOSE #2
