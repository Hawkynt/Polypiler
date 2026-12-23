' ARRAY SORT and ARRAY SCAN: ranges, DESCEND, TAGARRAY, FROM ... TO and every relation
DIM a%(1 TO 8), t&(1 TO 8), w??(0 TO 4), d#(3), s$(1 TO 6)
FOR i% = 1 TO 8: READ a%(i%): t&(i%) = i%: NEXT
DATA 5, -3, 9, 5, 0, -3, 12, 7
ARRAY SORT a%(), TAGARRAY t&()
FOR i% = 1 TO 8: PRINT a%(i%); t&(i%);: NEXT: PRINT
ARRAY SORT a%(3) FOR 4, DESCEND
FOR i% = 1 TO 8: PRINT a%(i%);: NEXT: PRINT
ARRAY SORT a%(8) FOR 0
ARRAY SORT a%(), ASCEND
FOR i% = 1 TO 8: PRINT a%(i%);: NEXT: PRINT
w??(0) = 65535: w??(1) = 1: w??(2) = 40000: w??(3) = 0: w??(4) = 2
ARRAY SORT w??()
FOR i% = 0 TO 4: PRINT w??(i%);: NEXT: PRINT
d#(0) = 2.5: d#(1) = -1.25: d#(2) = 1E+10: d#(3) = 0
ARRAY SORT d#(), DESCEND
FOR i% = 0 TO 3: PRINT d#(i%);: NEXT: PRINT
s$(1) = "pear": s$(2) = "Apple": s$(3) = "fig": s$(4) = "banana": s$(5) = "apple": s$(6) = ""
ARRAY SORT s$()
FOR i% = 1 TO 6: PRINT "["; s$(i%); "]";: NEXT: PRINT
ARRAY SORT s$(), FROM 2 TO 3, DESCEND
FOR i% = 1 TO 6: PRINT "["; s$(i%); "]";: NEXT: PRINT
ARRAY SCAN a%(), = 7, TO f%: PRINT f%;
ARRAY SCAN a%(), = 8, TO f%: PRINT f%;
ARRAY SCAN a%(2), > 4, TO f%: PRINT f%;
ARRAY SCAN a%(2) FOR 2, > 4, TO f%: PRINT f%;
ARRAY SCAN a%(), < 0, TO f%: PRINT f%;
ARRAY SCAN a%(), <= -3, TO f%: PRINT f%;
ARRAY SCAN a%(), >= 12, TO f%: PRINT f%;
ARRAY SCAN a%(), <> -3, TO f%: PRINT f%;
ARRAY SCAN a%(), = 6.6, TO f%: PRINT f%
ARRAY SCAN w??(), > 39999, TO f&: PRINT f&;
ARRAY SCAN d#(), < 0, TO f&: PRINT f&
ARRAY SCAN s$(), = "fig", TO f%: PRINT f%;
ARRAY SCAN s$(), FROM 2 TO 3, = "pp", TO f%: PRINT f%;
ARRAY SCAN s$(), FROM 1 TO 1, = "b", TO f%: PRINT f%;
ARRAY SCAN s$(), >= "q", TO f%: PRINT f%
