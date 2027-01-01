' FIELDS.BAS with a record as wide as its windows (#4103): FIELD windows with LSET and RSET, bare PUT and GET, SETEOF
OPEN "F.DAT" FOR RANDOM AS #1 LEN = 15
FIELD #1, 4 AS a$, 6 AS b$, 5 AS c$
PRINT LEN(a$); LEN(b$); LEN(c$)
LSET a$ = "ab"
RSET b$ = "xyz"
LSET c$ = "123456"
PUT #1, 1
LSET a$ = "cdefgh"
RSET b$ = ""
PUT #1, 2
GET #1, 1
PRINT "["; a$; "]["; b$; "]["; c$; "]"; LEN(c$)
GET #1, 2
PRINT "["; a$; "]["; b$; "]"
GET #1, 5
PRINT ASC(a$); LEN(a$)
PRINT LOF(1)
CLOSE #1
OPEN "F.DAT" FOR RANDOM AS #2 LEN = 15
FIELD #2, 12 AS total$
Show 1
Show 2
CLOSE #2
OPEN "F.DAT" FOR BINARY AS #3
SEEK #3, 12
SETEOF #3
PRINT LOF(3)
SEEK #3, 40
SETEOF #3
PRINT LOF(3)
CLOSE #3
KILL "F.DAT"

SUB Show(r AS INTEGER)
  SHARED total$
  GET #2, r
  PRINT "{"; total$; "}"
END SUB
