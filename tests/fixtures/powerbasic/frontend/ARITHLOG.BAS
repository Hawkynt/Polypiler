' arithmetic and logic
DIM i AS INTEGER, l AS LONG
i = 7 : l = -7
PRINT i \ 2; l \ 2; i MOD 3; l MOD 3; 7.5 \ 2; 8.5 MOD 3
PRINT 5 AND 3; 5 OR 3; 5 XOR 3; NOT 5; 5 EQV 3; 5 IMP 3
PRINT 3 > 2; 3 < 2; 3 >= 3; 2 <= 1; 2 <> 2; 2 = 2
PRINT -i; -l; +i; ABS(-3); ABS(-2.5); ABS(4&); SGN(-3); SGN(0); SGN(2.5); SGN(-0.5)
PRINT INT(-2.5); FIX(-2.5); INT(2.7); FIX(2.7); CEIL(2.1); FRAC(2.75); INT(5)
PRINT CINT(2.5); CINT(3.5); CLNG(-2.5); CQUD(7.5); CBYT(300); CWRD(-1); CDWD(-1)
PRINT CSNG(1 / 3); CDBL(1 / 3); CEXT(2)
PRINT SQR(16); SIN(0); COS(0); TAN(0); ATN(0); EXP(0); LOG(1)
i = 32767 : i = i + 1 : PRINT i
l = 2147483647 : l = l + 1 : PRINT l
PRINT 1 + 2 * 3 - 4 / 2; (1 + 2) * 3; 2 ^ 3 ^ 2; -2 ^ 2
PRINT 10 / 4; 1 / 3 + 1 / 3
