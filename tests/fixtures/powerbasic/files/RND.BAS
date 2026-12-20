TYPE R
  i AS INTEGER
  l AS LONG
  q AS QUAD
  b AS BYTE
  w AS WORD
  dw AS DWORD
  s AS SINGLE
  d AS DOUBLE
  n AS STRING * 5
END TYPE
DIM a AS R, c AS R, v(1 TO 2) AS R
a.i = -2: a.l = -70000: a.q = -5000000000: a.b = 200: a.w = 60000: a.dw = 4000000000: a.s = 1.5: a.d = -0.1: a.n = "hi"
OPEN "R.DAT" FOR RANDOM AS #1 LEN = 40
PUT #1, 3, a
GET #1, 3, c
PRINT c.i; c.l; c.q; c.b; c.w; c.dw; c.s; c.d; "["; c.n; "]"
PRINT LOF(1)
GET #1, 1, v(2)
PRINT v(2).i; v(2).n; "|"
PUT #1, , a
PRINT LOF(1); LOC(1)
x% = 513
PUT #1, 1, x%
GET #1, 1, y%
t$ = "????"
GET #1, 1, t$
PRINT y%; ASC(t$); ASC(MID$(t$, 2)); LEN(t$)
CLOSE
OPEN "D.DAT" AS #2
PUT #2, 2, x%
PRINT LOF(2)
CLOSE
