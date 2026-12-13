bits 64
default_value equ 42

start:
        mov eax, [rbx+rcx*4+0x10]
        mov r8, [rel table]
        lea rsi, [rel table + 8]
        mov r9d, dword [r10+r11*8]
        mov sil, byte [rsp]
        add r15w, 7
        imul rax, rdx, default_value
        cmp qword [rbp-8], 0
        jae short start
        ret
table:  dq 1, 2, 3
