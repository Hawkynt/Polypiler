' TALLY, EXTRACT$, REMOVE$, INSTR and VERIFY at their edges, REPLACE, TRIM$, CHR$ of a list, the ASC
' statement, LSET and RSET, DIR$, ENVIRON$, and MKDIR and RMDIR that fail with errors 75 and 76
a$ = "the cat sat on the mat"
PRINT TALLY(a$, ""); TALLY("", "a"); TALLY("aaaa", "aa"); TALLY(a$, ANY ""); TALLY("abc", ANY "cba")
PRINT "["; EXTRACT$(a$, ""); "]["; EXTRACT$("", "x"); "]["; EXTRACT$(a$, ANY ""); "]"
PRINT "["; REMOVE$(a$, ""); "]["; REMOVE$("aaaa", "aa"); "]["; REMOVE$("abc", "abc"); "]"
PRINT INSTR(a$, ANY ""); INSTR(0, a$, ANY "c"); INSTR(-5, a$, ANY "h"); INSTR(30, a$, ANY "t"); INSTR(a$, ANY "zq")
PRINT VERIFY("", "a"); VERIFY(a$, ""); VERIFY(3, "aab", "a"); VERIFY(0, "ab", "a"); VERIFY(9, "ab", "a")
b$ = "xxx"
REPLACE "x" WITH "yy" IN b$
PRINT b$
REPLACE "" WITH "z" IN b$
PRINT b$
DIM c(2) AS STRING
c(1) = "aXbX"
REPLACE "X" WITH "-" IN c(1)
PRINT c(1)
PRINT "["; TRIM$(""); "]["; TRIM$("   "); "]["; TRIM$(" a b "); "]"
PRINT CHR$(72, 105); LEN(CHR$(0, 0, 0))
c$ = "abc"
ASC(c$, 0) = 65
ASC(c$, 3) = 321
PRINT c$
d$ = ""
LSET d$ = "abc"
PRINT "["; d$; "]"
DIM f AS STRING * 4
LSET f = "abcdef"
PRINT "["; f; "]";
RSET f = "z"
PRINT "["; f; "]"
OPEN "D1.TXT" FOR OUTPUT AS #1: CLOSE #1
OPEN "D2.TXT" FOR OUTPUT AS #1: CLOSE #1
OPEN "E.DAT" FOR OUTPUT AS #1: CLOSE #1
x$ = DIR$("D*.TXT")
DO WHILE LEN(x$)
  PRINT x$
  x$ = DIR$
LOOP
PRINT DIR$("d?.txt"); "|"; DIR$("*.DAT"); "|"; DIR$("NONE.*"); "|"; DIR$("NODIR\*.*"); "|"
KILL "D1.TXT": KILL "D2.TXT": KILL "E.DAT"
PRINT ENVIRON$("NOSUCHVAR_PB") = ""
ON ERROR RESUME NEXT
MKDIR "SUB1"
RMDIR "SUB1"
PRINT ERR;
MKDIR "SUB1"
MKDIR "SUB1"
PRINT ERR;
RMDIR "SUB1"
RMDIR "SUB1"
PRINT ERR
