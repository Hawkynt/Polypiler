bits 32
value   equ 5 + \
            3
        mov eax, value \
            * 2
        mov ebx, 1 ; a comment that continues \
        mov ecx, 2
        ret
