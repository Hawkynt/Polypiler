' strings
DIM s AS STRING, f AS STRING * 5, t$
s = "Hello" : f = "abcdefgh" : t$ = "xy"
PRINT "["; f; "]"; LEN(f); LEN(s)
f = "ab" : PRINT "["; f; "]"
PRINT LEFT$(s, 2); "|"; LEFT$(s, -1); "|"; RIGHT$(s, 3); "|"; RIGHT$(s, 0); "|"; MID$(s, 2); "|"; MID$(s, 0, 2); "|"; MID$(s, 2, 99)
PRINT UCASE$("aBc1"); LCASE$("AbC1"); "["; LTRIM$("  a "); "]["; RTRIM$(" a  "); "]["; LTRIM$("   "); "]"
PRINT INSTR("abcabc", "c"); INSTR(3, "abcabc", "c"); INSTR("abc", ""); INSTR(5, "abc", ""); INSTR(0, "abc", "a"); INSTR(9, "abc", "a")
PRINT ASC("A"); ASC(""); CHR$(66); STRING$(3, 65); STRING$(2, "xyz"); SPACE$(0); "|"
PRINT HEX$(-1); " "; HEX$(-1&); " "; OCT$(8); " "; BIN$(6, 8); " "; HEX$(2.5)
PRINT VAL("&HFFFF"); VAL("&H7FFF"); VAL("-&B11"); VAL("&O17"); VAL("&17"); VAL("1.5E3"); VAL("2D-2"); VAL("1 2 3"); VAL("abc"); VAL("+.5"); VAL("1E"); VAL("."); VAL("-")
s = "abcdef"
MID$(s, 2, 2) = "XYZ" : PRINT s
MID$(s, 5) = "123" : PRINT s
MID$(s, 9) = "Q" : PRINT s
PRINT "a" + "b" & "c"; "b" > "a"; "a" = "a"; "a" < "b"
PRINT REPEAT$(2, "ab"); STR$(12)
