' inline assembler: moves, arithmetic and its flags, jumps, multiply and divide, shifts, the stack and INT 21h
DIM v AS WORD, a AS INTEGER, c AS INTEGER, i AS INTEGER, lo AS INTEGER, hi AS INTEGER, b AS BYTE
!MOV AX, 1234
!MOV v, AX
PRINT v
n% = 0
!MOV CX, 5
L1:
n% = n% + 1
!DEC CX
!JNZ L1
PRINT n%
!MOV AX, &HFFFF
!ADD AX, 1
!MOV a, AX
!MOV CX, 0
!JNC D1
!MOV CX, 1
D1:
!MOV c, CX
PRINT a; c
!MOV AX, 5
!SUB AX, 7
!MOV i, AX
PRINT i
!MOV AX, 300
!MOV BX, 7
!MUL BX
!MOV lo, AX
!MOV hi, DX
PRINT lo; hi
!MOV DX, 0
!MOV BX, 8
!DIV BX
!MOV lo, AX
!MOV hi, DX
PRINT lo; hi
!MOV AX, -7
!CWD
!MOV BX, 2
!IDIV BX
!MOV lo, AX
!MOV hi, DX
PRINT lo; hi
!MOV AX, &H8001
!MOV CL, 1
!SHL AX, CL
!MOV lo, AX
!MOV AX, &H8001
!MOV hi, AX
PRINT lo; hi
!MOV AX, &H8000
!SAR AX, 3
!MOV lo, AX
!MOV AX, &H8000
!SHR AX, 3
!MOV hi, AX
PRINT lo; hi
!MOV AX, 11
!MOV BX, 22
!PUSH AX
!PUSH BX
!POP AX
!POP BX
!MOV lo, AX
!MOV hi, BX
PRINT lo; hi
!MOV AX, -3
!CMP AX, 2
!MOV CX, 0
!JL D2
!MOV CX, 1
D2:
!MOV c, CX
!MOV AX, -3
!CMP AX, 2
!MOV CX, 0
!JA D3
!MOV CX, 1
D3:
!MOV i, CX
PRINT c; i
!MOV AL, 200
!ADD AL, 100
!MOV b, AL
!MOV AH, 0
!ADC AH, 0
!MOV lo, AX
PRINT b; lo
!MOV BX, 5
!XCHG AX, BX
!MOV lo, AX
!MOV hi, BX
PRINT lo; hi
!MOV AX, 1
!NEG AX
!MOV lo, AX
!NOT AX
!MOV hi, AX
PRINT lo; hi
!MOV CX, 3
!MOV AX, 0
L2:
!ADD AX, 10
!MOV lo, AX
PRINT lo
!MOV AH, 2
!MOV DL, 65
!INT &H21
PRINT
!MOV AX, 0
!INC AX
!MOV v, AX
!MOV b, AL
PRINT v; b
