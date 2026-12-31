' The string manager's handles from inline assembler: GetStrLoc, GetStrLen and a write through
' the pointer GetStrLoc answers
DECLARE FUNCTION GetStrLoc(BYVAL handle AS INTEGER) AS DWORD
a$ = "XYZZY"
r% = 0
c% = 0
! push Word Ptr a$        ; string handle on the stack
! call GetStrLoc          ; DX:AX = far data pointer, CX = length
! mov  ES, DX
! mov  BX, AX
! mov  AL, ES:[BX]        ; first character
! xor  AH, AH
! mov  r%, AX
! mov  c%, CX
PRINT r%; c%
! mov  byte ptr ES:[BX+4], 33
PRINT a$
b$ = "abc"
! mov  AX, b$
! push AX
! call GetStrLen
! mov  n%, AX
PRINT n%
END
