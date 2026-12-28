' UNION: fields that share their bytes
TYPE Pair
  lo AS WORD
  hi AS WORD
END TYPE
UNION Cell
  l AS DWORD
  p AS Pair
  b(0 TO 3) AS BYTE
  s AS STRING * 4
  f AS SINGLE
END UNION
TYPE Holder
  tag AS INTEGER
  c AS Cell
  tail AS BYTE
END TYPE
UNION Big
  d AS DOUBLE
  q AS QUAD
END UNION
UNION Square
  l AS LONG
  m(1, 1) AS BYTE
END UNION
DIM g2 AS Square
DIM c AS Cell, k AS Cell, h AS Holder, g AS Big
DIM us(2) AS Cell
DIM i AS INTEGER
PRINT LEN(c); SIZEOF(c); LEN(h); SIZEOF(g)
PRINT c.l; c.b(0); ASC(c.s)
c.l = &H41424344
PRINT c.p.lo; c.p.hi; c.b(0); c.b(3); c.s
c.p.hi = 1
PRINT HEX$(c.l)
FOR i = 0 TO 3
  c.b(i) = 48 + i
NEXT i
PRINT c.s; HEX$(c.l)
c.s = "AB"
PRINT c.b(2); c.b(3); HEX$(c.p.lo)
c.f = 1
PRINT HEX$(c.l)
k = c
k.b(0) = 0
PRINT HEX$(c.l); " "; HEX$(k.l)
h.tag = 7: h.c.l = 258: h.tail = 9
PRINT h.c.b(0); h.c.b(1); h.c.p.lo; h.tag; h.tail
g.d = 1
PRINT g.q \ 4294967296
OPEN "U.DAT" FOR BINARY AS #1
PUT #1, 1, h
SEEK #1, 0
GET$ #1, 7, t$
FOR i = 1 TO LEN(t$): PRINT ASC(MID$(t$, i, 1)); : NEXT
PRINT
DIM h2 AS Holder
GET #1, 1, h2
PRINT h2.c.l; h2.tail
CLOSE #1
KILL "U.DAT"
us(1).b(2) = 1
i = 3
us(2).b(i) = 2
SetIt us(0)
PRINT us(1).l; us(2).l; us(0).l
SetIt c
PRINT HEX$(c.l)
g2.m(1, 0) = 1
g2.m(0, 1) = 2
i = 1
g2.m(i, i) = 3
PRINT HEX$(g2.l)

SUB SetIt (x AS Cell)
  x.b(1) = 2
END SUB
