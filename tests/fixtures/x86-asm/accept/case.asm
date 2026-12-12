BITS 32
Start:  MOV EAX, DWORD [EBX+ECX*2]
        Movzx Ecx, Word [Esi]
start:  mov al, BYTE [edi]
        JMP Start
        jmp start
