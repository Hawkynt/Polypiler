' DATA, PRINT layout and in-place statements
DATA 1, 2.5, "three", four
READ a%, b!, c$, d$
PRINT a%; b!; c$; d$
RESTORE second
READ e%
PRINT e%
second:
DATA 42
PRINT "a", "b", 1, -2
PRINT "x"; TAB(10); "y"; SPC(3); "z"
PRINT 1, : PRINT 2
PRINT "abcdefghijklmnopq", "r"
x% = 1 : y% = 2 : SWAP x%, y% : PRINT x%; y%
INCR x%, 5 : DECR y%, 2 : PRINT x%; y%
w% = 1 : SHIFT LEFT w%, 4 : PRINT w%
SHIFT RIGHT w%, 2 : PRINT w%
w% = -32768 : ROTATE LEFT w%, 1 : PRINT w%
PRINT
PRINT ;
PRINT "end"
