using NUnit.Framework;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// The PowerBASIC 3.5 constructs the frontend imports (#2348), each a small program and the text
/// PowerBASIC prints for it. The values follow PB-Compiler's runtime and the PowerBASIC 3.5 reference
/// as PB-Compiler's <c>docs/DIALECTS.md</c> states it.
/// </summary>
[TestFixture]
public sealed class PowerBasicLanguageTests {

  private static readonly object[] _programs = [
    // Lexing: continuation lines, comments, REM, type suffixes, radix literals, the DOS end-of-file mark.
    new object[] { "PRINT 1 + _\n  2\nPRINT \"a_\" ' _\nREM x\nPRINT 3 : REM y\n", " 3 \na_\n 3 \n" },
    new object[] { "PRINT \"it's\"; 2 ' note\n", "it's 2 \n" },
    new object[] { "PRINT &HFF; &H7FFF; &HFFFF; &H8000&; &O777; &B1111; &17\n", " 255  32767 -1  32768  511  15  15 \n" },
    new object[] { "d??? = 4000000000\nl& = -1\ni% = -1\nq&& = -1\nw?? = 50000\nPRINT (d??? > 100); (d??? > l&); (d??? > i%); (d??? > -1); (d??? > q&&); (d??? = 4000000000); (l& < d???); (w?? > i%); (d??? > 2.5)\n", "-1  0  0 -1 -1 -1  0 -1 -1 \n" },
    new object[] { "%M = -1\nd??? = 4000000000\nl& = 1\nPRINT (d??? > -1&); (d??? > (-1)); (d??? > 0 - 1); (d??? > -l&); (d??? > %M); (d??? > &HFFFF); (d??? > -100000); (d??? < -1); (-1 < d???); (d??? MOD 3 > d???)\n", "-1 -1 -1 -1  0  0 -1  0 -1  0 \n" },
    new object[] { "PRINT &O177777; &O0177777; &O377777; &H0FFFF; &H00FF + 32767; &H0FFFFFFFF; &H1FFFF; &H0\n", "-1  65535  131071  65535  33022  4294967295  131071  0 \n" },
    new object[] { "PRINT 1#; 2.5##; 3@; 4@@; 5&&; 6?; 7??; 8???; 9!; 10%; 11&\n", " 1  2.5  3  4  5  6  7  8  9  10  11 \n" },
    new object[] { "PRINT 1.5E3; 1.5D3; 2E-3; .5; 5.; 1E+2\n", " 1500  1500  .002  .5  5  100 \n" },
    new object[] { "FOR i = 1 TO 2 : FOR j = 1 TO 2 : PRINT i; j; : NEXT j, i\n", " 1  1  1  2  2  1  2  2 " },
    // Metastatements.
    new object[] { "$IF 0\nPRINT 1\n$IF 1\nPRINT 2\n$ENDIF\n$ELSE\nPRINT 3\n$ENDIF\n", " 3 \n" },
    new object[] { "%A = 2\n$IF %A = 1\nPRINT 1\n$ELSEIF %A = 2\nPRINT 2\n$ELSEIF %A = 2\nPRINT 22\n$ELSE\nPRINT 3\n$ENDIF\n", " 2 \n" },
    new object[] { "$IF NOT 0\nPRINT 1\n$ENDIF\n$DYNAMIC\n$STACK 4096\n$CPU 80386\nPRINT 2\n", " 1 \n 2 \n" },
    new object[] { "%BIG = &H10000\n%NEG = -5\nPRINT %BIG; %NEG; %BIG \\ 2\n", " 65536 -5  32768 \n" },
    // Integer arithmetic wraps at its type; real division and powers.
    new object[] { "DIM b AS BYTE, w AS WORD, d AS DWORD\nb = 250 : b = b + 10 : w = 0 : w = w - 1 : d = 0 : d = d - 1\nPRINT b; w; d\n", " 4  65535  4294967295 \n" },
    new object[] { "DIM q AS QUAD\nq = 9223372036854775807 : PRINT q\nq = 1 : SHIFT LEFT q, 40 : PRINT q\n", " 9.22337203685478E+18 \n 1099511627776 \n" },
    new object[] { "i% = 7.5 : j% = 6.5 : k% = -2.5 : l& = 1E10 : PRINT i%; j%; k%; l&\n", " 8  6 -2  1410065408 \n" },
    new object[] { "PRINT 7 \\ 2; -7 \\ 2; 7 MOD -2; 2 ^ -1; 0 ^ 0; 4 ^ .5\n", " 3 -3  1  .5  1  2 \n" },
    new object[] { "a& = 100000 : b% = 3 : PRINT a& * b%; a& \\ b%; a& / 8\n", " 300000  33333  12500 \n" },
    new object[] { "x! = 1.5 : y# = 2.25 : PRINT x! + y#; x! * 2; y# - x!; -x!\n", " 3.75  3  .75 -1.5 \n" },
    // Relations, logic and their use as conditions.
    new object[] { "a$ = \"abc\"\nIF a$ = \"abc\" AND LEN(a$) = 3 THEN PRINT \"yes\"\nIF a$ < \"b\" OR 0 THEN PRINT \"less\"\nIF NOT a$ = \"x\" THEN PRINT \"not\"\n", "yes\nless\nnot\n" },
    new object[] { "x = 5\nIF x THEN PRINT \"true\"\nIF x AND 2 THEN PRINT \"bits\" ELSE PRINT \"no bits\"\nPRINT (x > 1) + (x > 2); x = 5 OR x = 6\n", "true\nno bits\n-2 -1 \n" },
    new object[] { "PRINT 1 < 2 < 3; 3 > 2 > 1; \"a\" <> \"b\"; \"a\" >= \"a\"; \"a\" <= \"\"\n", "-1  0 -1 -1  0 \n" },
    // Built-in functions.
    new object[] { "PRINT ABS(-5); ABS(-5&); ABS(-2.5#); SGN(-1#); SGN(0&); INT(-1.5#); FIX(-1.5!); CEIL(-1.5); FRAC(-1.25)\n", " 5  5  2.5 -1  0 -2 -1 -1 -.25 \n" },
    new object[] { "PRINT SQR(2#); EXP(1); LOG(10#); SIN(1); COS(1#); TAN(1); ATN(1#)\n", " 1.4142135623731  2.71828182845905  2.30258509299405  .841470984807897  .54030230586814  1.5574077246549  .785398163397448 \n" },
    new object[] { "PRINT CINT(-2.5); CLNG(2.5#); CQUD(-7.5); CBYT(255); CWRD(70000); CDWD(5); CSNG(2); CDBL(2.5); CEXT(1 / 4)\n", "-2  2 -8  255  4464  5  2  2.5  .25 \n" },
    new object[] { "PRINT LEN(\"\"); LEN(5%); LEN(5&); LEN(1#); LEN(\"abc\")\n", " 0  2  4  8  3 \n" },
    new object[] { "PRINT HEX$(255); \" \"; HEX$(-1&&); \" \"; OCT$(-1); \" \"; BIN$(5); \" \"; HEX$(255, 4); \" \"; BIN$(0)\n", "FF FFFF 177777 101 00FF 0\n" },
    new object[] { "PRINT HEX$(-1.0); \" \"; HEX$(-40000&); \" \"; HEX$(-32768&); \" \"; HEX$(-32769&); \" \"; HEX$(65535&); \" \"; HEX$(-1, 6); \" \"; OCT$(-1&); \" \"; BIN$(-2&)\n", "FFFF FFFF63C0 8000 FFFF7FFF FFFF 00FFFF 177777 1111111111111110\n" },
    new object[] { "d??? = 4294934528???\nPRINT HEX$(d???); \" \"; HEX$(1099511627776&&); \" \"; HEX$(4294967295&&); \" \"; HEX$(3000000000&&)\n", "8000 0 FFFF B2D05E00\n" },
    new object[] { "PRINT STR$(1); STR$(-1); STR$(1.5#); STR$(1E+20); STR$(100000!); STR$(0.1#)\n", " 1-1 1.5 1E+20 100000 .1\n" },
    new object[] { "PRINT ASC(\"abc\"); CHR$(72); STRING$(0, 65); \"|\"; SPACE$(2); \"|\"; UCASE$(\"\"); LCASE$(\"Q\")\n", " 97 H|  |q\n" },
    new object[] { "s$ = \"a,b,,c\" : PRINT INSTR(s$, \",\"); INSTR(-1, s$, \",\"); INSTR(s$, \"zz\"); LEFT$(s$, 0); RIGHT$(s$, 9); MID$(s$, 3, 0); MID$(s$, 99)\n", " 2  2  0 a,b,,c\n" },
    new object[] { "PRINT VAL(\"  12abc\"); VAL(\"-3.5\"); VAL(\"&B101\"); VAL(\"&H\"); VAL(\"1e2\"); VAL(\"12.5.3\"); VAL(\"\")\n", " 12 -3.5  5  0  100  12.5  0 \n" },
    new object[] { "PRINT LBOUND(x()); UBOUND(x())\nDIM x(-2 TO 2)\n", "-2  2 \n" },
    // PRINT: separators, zones, TAB and SPC, numbers of every type.
    new object[] { "PRINT \"a\";\nPRINT \"b\",\nPRINT \"c\"\nPRINT\nPRINT TAB(3); \"x\"; TAB(2); \"y\"\nPRINT SPC(-1); \"z\"; SPC(0); \"w\"\n", "ab            c\n\n  x\n y\nzw\n" },
    new object[] { "PRINT 1 2\nPRINT \"a\" \"b\"\nPRINT , \"z\"\n", " 1  2 \nab\n              z\n" },
    new object[] { "PRINT TAB(80); \"a\"\nPRINT \"a\",, \"b\"\n", "                                                                               a\na                           b\n" },
    // Variables and default types.
    new object[] { "DEFLNG L\nDEFDBL D\nDEFQUD Q\nDEFBYT B\nDEFWRD W\nDEFDWD U\nDEFEXT E\nDEFFIX F\nDEFBCD G\nDEFFLX H\nDEFSNG S\nl = 70000 : d = 1 / 3 : q = 2 : b = 300 : w = -1 : u = 1 : e = 2 : f = 1.5 : g = 2.5 : h = \"t\" : s = 1 / 3\nPRINT l; d; q; b; w; u; e; f; g; h; s\n", " 70000  .333333333333333  2  44  65535  1  2  1.5  2.5 t .3333333 \n" },
    new object[] { "DIM a AS STRING * 3, b AS FLEX, c AS EXT, d AS BCD, e AS FIX\na = \"x\" : b = \"y\" : c = 1 : d = 2 : e = 3\nPRINT \"[\"; a; \"]\"; b; c; d; e\n", "[x  ]y 1  2  3 \n" },
    new object[] { "x = 1 : x$ = \"s\" : x% = 2 : x& = 3\nPRINT x; x$; x%; x&\n", " 1 s 2  3 \n" },
    new object[] { "LET a = 4 : PRINT a\n", " 4 \n" },
    // Control flow.
    new object[] { "FOR x! = 0 TO 1 STEP .25 : PRINT x!; : NEXT\nPRINT\nFOR i& = 5 TO 1 STEP -2 : PRINT i&; : NEXT\n", " 0  .25  .5  .75  1 \n 5  3  1 " },
    new object[] { "s = 0\nFOR i = 1 TO 3 : FOR j = 1 TO 3\nIF j = 2 THEN ITERATE\nIF i = 3 THEN EXIT FOR\ns = s + j : NEXT j, i\nPRINT s; i; j\n", " 8  4  1 " + "\n" },
    new object[] { "i = 0\nDO\nINCR i\nIF i = 2 THEN ITERATE DO\nIF i > 3 THEN EXIT LOOP\nPRINT i;\nLOOP WHILE i < 9\n", " 1  3 " },
    new object[] { "i = 3\nWHILE i\nDECR i\nIF i = 1 THEN EXIT LOOP\nWEND\nPRINT i\nDO WHILE 0 : LOOP\nDO UNTIL -1 : LOOP\n", " 1 \n" },
    new object[] { "x = 2\nSELECT CASE x * 2\nCASE >= 5 : PRINT \"big\"\nCASE <> 4 : PRINT \"other\"\nCASE 4 : PRINT \"four\"\nEND SELECT\nSELECT CASE x\nCASE ELSE : PRINT \"else\"\nEND SELECT\nSELECT CASE x\nEND SELECT\n", "four\nelse\n" },
    new object[] { "SELECT CASE \"b\"\nCASE \"a\", \"b\" : PRINT 1\nCASE \"c\" TO \"d\" : PRINT 2\nEND SELECT\nSELECT CASE 2.5\nCASE 1 TO 2 : PRINT \"low\"\nCASE > 2 : PRINT \"high\"\nEND SELECT\n", " 1 \nhigh\n" },
    new object[] { "IF 0 THEN PRINT 1 ELSE IF 1 THEN PRINT 2 ELSE PRINT 3\nIF 1 THEN 10\nPRINT \"skipped\"\n10 PRINT \"line 10\"\nIF 0 THEN 20 ELSE 30\n20 PRINT 20\n30 PRINT 30\n", " 2 \nline 10\n 30 \n" },
    new object[] { "x = 1\nIF x = 1 THEN\nEND IF\nIF x = 2 THEN\nPRINT 2\nELSEIF x = 3 THEN\nPRINT 3\nEND IF\nPRINT \"done\"\n", "done\n" },
    new object[] { "GOSUB a\nPRINT \"back\"\nEND\na: GOSUB b\nRETURN\nb: PRINT \"b\" : RETURN\n", "b\nback\n" },
    new object[] { "i = 0\ntop: i = i + 1\nSELECT CASE i\nCASE 1 : GOTO top\nCASE 2\nIF i = 2 THEN EXIT SELECT\nPRINT \"never\"\nEND SELECT\nPRINT i\n", " 2 \n" },
    new object[] { "FOR i = 1 TO 3\nDO\nIF i = 2 THEN EXIT FOR\nEXIT DO\nLOOP\nPRINT i;\nNEXT\nPRINT \"|\"; i\n", " 1 | 2 \n" },
    new object[] { "FOR i = 1 TO 3\nWHILE -1\nIF i = 2 THEN ITERATE FOR\nEXIT LOOP\nWEND\nPRINT i;\nNEXT\n", " 1  3 " },
    new object[] { "ON 0 GOTO a, b\nPRINT \"none\"\nON 2 GOTO a, b\na: PRINT \"a\"\nb: PRINT \"b\"\nx = 3 : ON x - 1 GOSUB c, d\nEND\nc: PRINT \"c\" : RETURN\nd: PRINT \"d\" : RETURN\n", "none\nb\nd\n" },
    new object[] { "PRINT 1\nSTOP\nPRINT 2\n", " 1 \n" },
    new object[] { "PRINT 1\nSYSTEM\n", " 1 \n" },
    new object[] { "GOTO 100\n100 PRINT \"n\"\nEND\n", "n\n" },
    new object[] { "SUB S\nPRINT \"s\"\nEND\nPRINT \"after\"\nEND SUB\nCALL S\nPRINT \"main\"\n", "s\n" },
    // SWAP, INCR, DECR, SHIFT, ROTATE, MID$ =.
    new object[] { "a$ = \"x\" : b$ = \"y\" : SWAP a$, b$ : PRINT a$; b$\nDIM v(1) : v(0) = 1 : v(1) = 2 : SWAP v(0), v(1) : PRINT v(0); v(1)\n", "yx\n 2  1 \n" },
    new object[] { "x! = 1.5 : INCR x! : DECR x!, .5 : PRINT x!\nDIM b AS BYTE : DECR b : PRINT b\n", " 2 \n 255 \n" },
    new object[] { "DIM b AS BYTE, w AS WORD, d AS DWORD, l AS LONG, q AS QUAD\nb = 129 : ROTATE LEFT b, 1 : w = 1 : ROTATE RIGHT w, 1 : d = 1 : ROTATE RIGHT d, 1 : l = -8 : SHIFT RIGHT l, 1 : q = 1 : ROTATE RIGHT q, 1\nPRINT b; w; d; l; q\n", " 3  32768  2147483648  2147483644 -9.22337203685478E+18 \n" },
    new object[] { "DIM b AS BYTE : b = 255 : SHIFT RIGHT b, 4 : PRINT b\ni% = -1 : SHIFT RIGHT i%, 1 : PRINT i%\nDIM v(2) AS INTEGER : v(1) = 3 : SHIFT LEFT v(1), 2 : PRINT v(1)\nz& = &H80000000 : SHIFT RIGHT z&, 4 : PRINT z&\nm% = -2 : SHIFT RIGHT m%, 20 : PRINT m%\nk% = -2 : SHIFT RIGHT k%, 0 : PRINT k%\nq&& = -8 : SHIFT RIGHT q&&, 60 : PRINT q&&\n", " 15 \n 32767 \n 12 \n 134217728 \n 0 \n-2 \n 15 \n" },
    new object[] { "s$ = \"hello\" : MID$(s$, 1) = \"J\" : PRINT s$\nMID$(s$, 4, 9) = \"pXYZ\" : PRINT s$\nMID$(s$, 0) = \"q\" : PRINT s$\nDIM a$(1) : a$(1) = \"abc\" : MID$(a$(1), 2, 1) = \"_\" : PRINT a$(1)\n", "Jello\nJelpX\nqelpX\na_c\n" },
    // Procedures.
    new object[] { "DECLARE FUNCTION f (a, b)\nPRINT f(1, 2)\nFUNCTION f (a, b)\nf = a * 10 + b\nEND FUNCTION\n", " 12 \n" },
    new object[] { "SUB Inc (BYVAL x%, y%)\nx% = x% + 1 : y% = y% + 1\nEND SUB\na% = 1 : b% = 1 : Inc a%, b% : PRINT a%; b%\nInc 1, a% + 1\nDIM v%(2) : Inc 0, v%(2) : PRINT v%(2)\n", " 1  2 \n 1 \n" },
    new object[] { "SUB Twice (x AS DOUBLE)\nx = x * 2\nEND SUB\nDIM d AS DOUBLE : d = 1.5 : CALL Twice(d) : CALL Twice(d) : PRINT d\nSUB Nothing\nEND SUB\nCALL Nothing()\n", " 6 \n" },
    new object[] { "FUNCTION Count%\nSTATIC n%\nn% = n% + 1\nCount% = n%\nEND FUNCTION\nPRINT Count%; Count%; Count%\n", " 1  2  3 \n" },
    new object[] { "FUNCTION Fib& (n&)\nIF n& < 2 THEN Fib& = n& ELSE Fib& = Fib&(n& - 1) + Fib&(n& - 2)\nEND FUNCTION\nPRINT Fib&(20)\n", " 6765 \n" },
    new object[] { "FUNCTION Up$ (s$)\nUp$ = UCASE$(s$)\nEXIT FUNCTION\nUp$ = \"x\"\nEND FUNCTION\nSUB Early\nPRINT \"a\";\nEXIT SUB\nPRINT \"b\";\nEND SUB\nPRINT Up$(\"q\") : Early : PRINT\n", "Q\na\n" },
    new object[] { "DIM SHARED count AS INTEGER\nSUB Tick\nINCR count\nEND SUB\nCALL Tick : Tick : PRINT count\nDIM SHARED names$(2)\nSUB Name1\nnames$(1) = \"n\"\nEND SUB\nCALL Name1 : PRINT names$(1)\n", " 2 \nn\n" },
    new object[] { "total = 5\nSUB Show\nSHARED total\nPRINT total\ntotal = 7\nEND SUB\nCALL Show : PRINT total\n", " 5 \n 7 \n" },
    new object[] { "DIM v(3)\nSUB Fill\nSHARED v()\nv(3) = 9\nEND SUB\nCALL Fill : PRINT v(3)\n", " 9 \n" },
    new object[] { "SUB Local1\nloc = 3 : PRINT loc\nEND SUB\nloc = 1 : CALL Local1 : PRINT loc\n", " 3 \n 1 \n" },
    new object[] { "DEF FNtwice (x) = x * 2\nDEF FNsum% (a%, b%)\nFNsum% = a% + b% + k%\nEND DEF\nk% = 10\nPRINT FNtwice(3); FNsum%(1, 2)\nDEF FNk = k% * 2\nPRINT FNk\n", " 6  13 \n 20 \n" },
    new object[] { "DEF FNfirst$ (s$)\nIF LEN(s$) = 0 THEN FNfirst$ = \"-\" : EXIT DEF\nFNfirst$ = LEFT$(s$, 1)\nEND DEF\nPRINT FNfirst$(\"\"); FNfirst$(\"abc\")\n", "-a\n" },
    new object[] { "FUNCTION F (x)\nF = x + 1\nEND FUNCTION\nSUB S (a)\nPRINT a\nEND SUB\nS F(1)\nS (F(2))\nCALL S((3))\ny = F(F(0)) : PRINT y\n", " 2 \n 3 \n 3 \n 2 \n" },
    new object[] { "SUB Swap2 (a$, b$)\nSWAP a$, b$\nEND SUB\nx$ = \"1\" : y$ = \"2\" : Swap2 x$, y$ : PRINT x$; y$\n", "21\n" },
    new object[] { "SUB R (x)\nREAD x\nEND SUB\nDATA 4\nR v : PRINT v\n", " 4 \n" },
    new object[] { "SUB Loop1 (n%)\nFOR n% = 1 TO 3 : NEXT\nEND SUB\nm% = 0 : Loop1 m% : PRINT m%\n", " 4 \n" },
    // Records.
    new object[] { "TYPE R\na AS INTEGER\nb AS STRING * 2\nc AS DOUBLE\nEND TYPE\nDIM x AS R, y AS R\nx.a = 1 : x.b = \"q\" : x.c = 2.5\ny = x : x.a = 5\nPRINT x.a; y.a; \"[\"; y.b; \"]\"; y.c\n", " 5  1 [q ] 2.5 \n" },
    new object[] { "TYPE P\nx AS LONG\ny AS LONG\nEND TYPE\nSUB Move (p AS P)\np.x = p.x + 1\nEND SUB\nFUNCTION Sum& (p AS P)\nSum& = p.x + p.y\nEND FUNCTION\nDIM a AS P, v(2) AS P\na.y = 10 : Move a : PRINT Sum&(a)\nv(1).x = 3 : Move v(1) : PRINT v(1).x; Sum&(v(1))\n", " 11 \n 4  4 \n" },
    new object[] { "TYPE In\nn AS INTEGER\nEND TYPE\nTYPE Out\ni AS In\nk AS BYTE\nEND TYPE\nDIM o AS Out, p AS Out\no.i.n = 7 : o.k = 1 : p = o\nPRINT p.i.n; p.k\nDIM w(1 TO 2) AS Out\nw(2).i.n = 8 : i = 2 : w(1) = w(i) : PRINT w(1).i.n\n", " 7  1 \n 8 \n" },
    new object[] { "TYPE T\nv AS SINGLE\nEND TYPE\nDIM a(1) AS T, b(1) AS T\na(0).v = 1 : a(1).v = 2\nSWAP a(0), a(1) : PRINT a(0).v; a(1).v\nREDIM d(3) AS T : d(3).v = 4 : REDIM PRESERVE d(4) : PRINT d(3).v\nERASE a : PRINT a(1).v\n", " 2  1 \n 4 \n 0 \n" },
    // Arrays.
    new object[] { "OPTION BASE 1\nDIM a(3)\nPRINT LBOUND(a); UBOUND(a)\n", " 1  3 \n" },
    new object[] { "DIM e%(2)\nOPTION BASE 1\nPRINT LBOUND(e%); UBOUND(e%)\nREDIM e%(3)\nPRINT LBOUND(e%); UBOUND(e%)\nDIM a%(4, 5)\nPRINT LBOUND(a%, 2)\nOPTION BASE 0\nREDIM b%(3)\nPRINT LBOUND(b%)\n", " 0  2 \n 1  3 \n 1 \n 0 \n" },
    new object[] { "OPTION BASE 1\nTYPE T\nf(2) AS INTEGER\nEND TYPE\nOPTION BASE 0\nDIM t AS T\nt.f(1) = 5 : t.f(2) = 6\nPRINT t.f(1); t.f(2); LEN(t)\nS\nSUB S\nDIM s(2)\nPRINT LBOUND(s)\nEND SUB\n", " 5  6  4 \n 0 \n" },
    new object[] { "DIM m%(1 TO 2, 0 TO 1, 5)\nm%(2, 1, 5) = 7 : PRINT m%(2, 1, 5); UBOUND(m%, 3); LBOUND(m%, 1); UBOUND(m%)\n", " 7  5  1  2 \n" },
    new object[] { "n = 3\nDIM a(n)\na(3) = 1 : PRINT UBOUND(a); a(3)\nREDIM b(n + 1, 2)\nPRINT UBOUND(b, 1); UBOUND(b, 2)\n", " 3  1 \n 4  2 \n" },
    new object[] { "DIM s$(2) : s$(2) = \"x\" : REDIM PRESERVE s$(4) : PRINT s$(2); LEN(s$(4))\nREDIM PRESERVE s$(1) : PRINT UBOUND(s$)\nDIM f(2) AS STRING * 2 : PRINT \"[\"; f(1); \"]\"\n", "x 0 \n 1 \n[\0\0]\n" },
    new object[] { "DIM a(2) AS LONG, s$(1), f(1) AS STRING * 1\na(2) = 5 : s$(1) = \"q\" : f(0) = \"z\"\nERASE a, s$, f\nPRINT a(2); \"[\"; s$(1); \"][\"; f(0); \"]\"\n", " 0 [][\0]\n" },
    new object[] { "DIM d() AS INTEGER\nPRINT UBOUND(d)\nREDIM d(2)\nd(2) = 1\nERASE d\nREDIM d(1 TO 1)\nPRINT LBOUND(d); d(1)\n", "-1 \n 1  0 \n" },
    new object[] { "DIM a(5)\nFOR i = 0 TO 5 : a(i) = i * 2 : NEXT\nk = 2 : a(k + 1) = a(k) + a(k * 2) : PRINT a(3)\nINCR a(1) : PRINT a(1)\n", " 12 \n 3 \n" },
    // DATA, READ, RESTORE.
    new object[] { "READ a, b$, c%\nPRINT a; b$; c%\nRESTORE\nREAD d\nPRINT d\nDATA 1.5, \"x, y\", -3\n", " 1.5 x, y-3 \n 1.5 \n" },
    new object[] { "DATA 1, , \"\", abc  \nREAD a, b, c$, d$\nPRINT a; b; \"[\"; c$; \"][\"; d$; \"]\"\n", " 1  0 [][abc]\n" },
    new object[] { "RESTORE 20\nREAD x\nPRINT x\n10 DATA 1\n20 DATA 2\nSUB S\nDATA 3\nEND SUB\nREAD y : PRINT y\n", " 2 \n 3 \n" },
    new object[] { "DATA \"unclosed\nREAD a$ : PRINT a$\n", "unclosed\n" },
    new object[] { "DATA &H10, 1E2, -.5\nREAD a, b, c : PRINT a; b; c\n", " 16  100 -.5 \n" },
    // Conditions: logical AND and OR of relations, NOT, parentheses, calls on the right.
    new object[] { "a = 1 : b = 2\nIF a = 1 AND b = 2 THEN PRINT 1\nIF (a = 2) OR (b = 2) THEN PRINT 2\nIF NOT a = 2 AND b = 2 THEN PRINT 3\nIF a = 1 AND (b = -a) THEN PRINT 4 ELSE PRINT 5\n", " 1 \n 2 \n 3 \n 5 \n" },
    new object[] { "TYPE T\nx AS INTEGER\nEND TYPE\nDIM r AS T : r.x = 1\nIF r.x = 1 AND r.x <> 2 THEN PRINT \"r\"\nIF (r.x = 1) THEN PRINT \"p\"\n", "r\np\n" },
    new object[] { "x! = 1.5 : i = 0\nDO : INCR i : LOOP UNTIL x! * i >= 3\nPRINT i\nDO : DECR i : LOOP UNTIL i < 1\nDO : INCR i : LOOP UNTIL i > 2\nDO : DECR i : LOOP UNTIL i <= 1\nDO : INCR i : LOOP UNTIL i <> 1\nDO : INCR i : LOOP UNTIL NOT i < 5\nDO : DECR i : LOOP WHILE NOT i = 3\nPRINT i\n", " 2 \n 3 \n" },
    new object[] { "x# = 0\nDO UNTIL x# = 1 : x# = x# + .5 : LOOP\nDO WHILE x# <> 2 : x# = x# + .5 : LOOP\nPRINT x#\nDO UNTIL (x# > 3) : x# = x# + 1 : LOOP\nPRINT x#\n", " 2 \n 4 \n" },
    new object[] { "DIM SHARED n\nFUNCTION Up (v)\nn = n + 1 : v = v + 1 : Up = n\nEND FUNCTION\nDO WHILE Up(n + 0) < 3 : PRINT n; : LOOP\nPRINT\nDO : LOOP UNTIL Up(1) > 4\nPRINT n\n", " 1  2 \n 5 \n" },
    new object[] { "s = 2 : FOR i = 1 TO 7 STEP s : PRINT i; : NEXT : PRINT\ns = -3 : FOR i = 7 TO 1 STEP s : PRINT i; : NEXT : PRINT\nFOR i = 1 TO 0 STEP 0 : PRINT i : NEXT : PRINT i\n", " 1  3  5  7 \n 7  4  1 \n 1 \n" },
    new object[] { "FOR i# = 1 TO 2 STEP .5 : PRINT i#; : NEXT : PRINT\nFOR q&& = 3 TO 1 STEP -1 : PRINT q&&; : NEXT\n", " 1  1.5  2 \n 3  2  1 " },
    // Taken apart: SELECT with CASE ELSE, a DO with a test at its end, nested loops left by jumps.
    new object[] { "FOR i = 1 TO 3\nSELECT CASE i\nCASE 1 : GOTO one\nCASE ELSE : PRINT \"else\"; i\nEND SELECT\none:\nNEXT\n", "else 2 \nelse 3 \n" },
    new object[] { "i = 0\nDO\nINCR i\nIF i = 2 THEN GOTO skip\nPRINT i;\nskip:\nLOOP UNTIL i >= 3\nPRINT\ni = 0\nDO\nINCR i\nIF i = 2 THEN GOTO skip2\nskip2:\nLOOP WHILE i < 3 AND i > 0\nPRINT i\n", " 1  3 \n 3 \n" },
    new object[] { "i = 0\nDO\nINCR i\nIF i = 1 THEN GOSUB s\nLOOP WHILE i < 2\nPRINT i\nDO\nGOSUB s\nEXIT DO\nLOOP\nEND\ns: PRINT \"s\"; : RETURN\n", "s 2 \ns" },
    new object[] { "FOR i = 1 TO 2\nFOR j = 1 TO 2\nIF j = 2 THEN ITERATE FOR\nIF i = 2 THEN EXIT FOR\nPRINT i; j;\nNEXT\nNEXT\nPRINT\nx: IF i < 0 THEN GOTO x\n", " 1  1 \n" },
    new object[] { "WHILE 1\nGOSUB g\nIF k > 1 THEN EXIT LOOP\nWEND\nPRINT k\nEND\ng: INCR k : RETURN\n", " 2 \n" },
    // Procedures: how arguments are passed, results read back, the names of the module.
    new object[] { "%A = 5\nSUB S (x)\nx = x + 1 : PRINT x\nEND SUB\nFUNCTION F\nF = 7\nEND FUNCTION\nS %A : S F : S (1) : PRINT F\n", " 6 \n 8 \n 2 \n 7 \n" },
    new object[] { "FUNCTION G%\nG% = 2\nG% = G% * 3\nEND FUNCTION\nPRINT G%\n", " 6 \n" },
    new object[] { "SUB W (a, b$, c%, d!)\nSELECT CASE a\nCASE 1 : a = 2\nEND SELECT\nDO WHILE c% < 4 : SHIFT LEFT c%, 1 : LOOP\nMID$(b$, 1) = \"X\"\nON 1 GOSUB z\nd! = d! + 1\nEXIT SUB\nz: RETURN\nEND SUB\nx = 1 : y$ = \"ab\" : z% = 1 : v! = 0\nW x, y$, z%, v!\nPRINT x; y$; z%; v!\n", " 2 Xb 4  1 \n" },
    new object[] { "FUNCTION Main\nMain = 1\nEND FUNCTION\nSUB Ply_Out\nPRINT \"o\"\nEND SUB\nPRINT Main : Ply_Out\n", " 1 \no\n" },
    new object[] { "DIM a AS INTEGER\nDIM a AS INTEGER\na = 3 : PRINT a; LEN(a); LEN(1&&); LEN(CBYT(1)); LEN(1##); LEN(1!)\n", " 3  2  8  1  10  4 \n" },
    new object[] { "a@ = 1.5 : b@@ = 2 : c$ = \"w\" : PRINT a@; b@@; c$; &H10#; &H8!\n", " 1.5  2 w 16  8 \n" },
    new object[] { "DIM a((1 + 1) * 2)\nPRINT UBOUND(a)\nPRINT \"\" + \"\"; \"\" + \"a\"; \"b\" + \"\"\n", " 4 \nab\n" },
    new object[] { "DIM v(2) AS STRING * 2, w(1 TO 2) AS STRING * 1\nTYPE R\ns AS STRING * 2\nEND TYPE\nDIM r(1) AS R\nr(1).s = \"ab\" : v(2) = \"cd\"\nERASE r, v\nPRINT \"[\"; r(1).s; \"][\"; v(2); \"]\"\n", "[\0\0][\0\0]\n" },
    // MAX, MIN and BIT: each argument evaluated once, the first of equals kept.
    new object[] { "PRINT MAX(1, 5, 3); MIN(2.5, -1); MAX$(\"b\", \"a\", \"c\"); MIN$(\"b\", \"a\"); MAX(1, 2.5#); MIN(3&, 3)\n", " 5 -1 ca 2.5  3 \n" },
    new object[] { "DIM SHARED c\nFUNCTION N\nc = c + 1 : N = c\nEND FUNCTION\nPRINT MAX(N, 0); MIN(N, 9); c\n", " 1  2  2 \n" },
    new object[] { "DIM d AS DWORD : d = &HFFFFFFFF\nPRINT BIT(5, 0); BIT(5, 1); BIT(-1&, 31); BIT(&H8000, 15); BIT(d, 31); BIT(1, 64)\n", " 1  0  1  1  1  1 \n" },
    // The boundaries of the stores and of the number text the issue names.
    new object[] { "DIM w1 AS WORD, w2 AS WORD, s AS LONG : w1 = 50000 : w2 = 40000 : s = w1 + w2 : PRINT s\n", " 90000 \n" },
    new object[] { "i% = 32767 + 1 : b? = 255 + 1 : w?? = -1 : PRINT i%; b?; w??\n", "-32768  0  65535 \n" },
    new object[] { "b? = .5 : i% = 1.5 : j% = 2.5 : c? = 254.5 : PRINT b?; i%; j%; c?\n", " 0  2  2  254 \n" },
    new object[] { "PRINT .5!; 1E-7!; 1E-8!; 1234567!; 12345678!\n", " .5  .0000001  1E-8  1234567  1.234568E+7 \n" },
    // Statements without an effect on a run without a screen, and END in a procedure.
    new object[] { "PRINT \"a\"\nEND\nPRINT \"b\"\n", "a\n" },
  ];

  [TestCaseSource(nameof(_programs))]
  public void Program_PrintsWhatPowerBasicPrints(string program, string printed)
    => Assert.That(PowerBasicRun.Run(program), Is.EqualTo(printed));

  /// <summary>DOS editors end a file with Ctrl+Z, which is no character of the program.</summary>
  [Test]
  public void TheEndOfFileMark_IsNoCharacterOfTheProgram()
    => Assert.That(PowerBasicRun.Output("T.BAS", "PRINT 1\r\nPRINT 2" + (char)26 + "\r\n" + (char)26), Is.EqualTo(" 1 \n 2 \n"));

}
