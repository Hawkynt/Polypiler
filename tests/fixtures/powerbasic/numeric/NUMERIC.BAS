f@ = 2.555 : PRINT f@; SIZEOF(f@)
f@ = -2.555 : g@ = 10 : h@ = 3 : PRINT f@; g@ / h@; CFIX(2.7); CBCD(2.7)
pbvFixDigits = 3 : f@ = 1 / 3 : PRINT f@; pbvFixDigits : f@ = 2.5555 : PRINT f@
pbvFixDigits = 2
PRINT pbvScrnCols; pbvScrnRows; pbvScrnBuff; pbvVTxtX2
b@@ = .1 : PRINT b@@ + .2; SIZEOF(b@@)
a% = 30000 : PRINT a% * a%; a% + a%; 30000 * 30000; 1& / 3
l& = 7 : PRINT l& / 3; l& * l&; (a% * a%) + (a% * a%); (a% * a%) + a%
q&& = 1000000000000000 : PRINT q&&; STR$(q&&); q&& \ 10
PRINT 1E50; 2E-39; .1234567; .12345678; 0.0001234567
h? = 200 : PRINT h? / 3; SQR(16); SIN(0)
v% = 16 : SELECT CASE v% : CASE IS > 15 : PRINT "a" : CASE ELSE : PRINT "-" : END SELECT
DIM x AS FIX : x = 1.005 : PRINT x; x * 2
k@ = 100 : k@ = k@ + 1 : PRINT k@; -k@
a% = 181 : b% = 181 : c% = a% * b% : PRINT c%; a% * b%
q&& = 999999999999999 : PRINT q&&
PRINT 3.4E38; 1.5E-38; 1E-50
