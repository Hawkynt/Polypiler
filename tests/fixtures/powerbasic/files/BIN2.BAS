' BIN.BAS past the errors that end it: SEEK 0 for -5 (63, #4102), GET$ for INPUT$ (54, #4106), GET$ of 0 bytes for -1 (15, #4116)
OPEN "B.DAT" FOR BINARY AS #1
PUT$ #1, "0123456789"
SEEK #1, 3
GET$ #1, 4, s$
PRINT s$; SEEK(1); LOC(1); EOF(1)
SEEK 1, 0
PRINT SEEK(1)
SEEK #1, 20
PUT$ #1, "X"
PRINT LOF(1)
SEEK #1, 8
GET$ #1, 100, t$
GET$ #1, 3, u$
PRINT t$; "|"; LEN(u$); EOF(1)
x& = -1
PUT #1, 2, x&
GET #1, 1, y&
PRINT y&
PUT #1, , x&
PRINT LOF(1)
GET$ #1, 0, s$
PRINT "["; s$; "]"
CLOSE #1
OPEN "B.DAT" FOR BINARY AS #1
PRINT LOF(1)
CLOSE
