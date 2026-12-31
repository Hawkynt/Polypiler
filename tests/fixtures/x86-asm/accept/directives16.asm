; 16-bit code with 16-bit addresses and segment overrides.
bits 16
org 0x100
section .text
global main
extern helper
main:   mov ax, [bx+si]
        mov dx, [bp+di+4]
        mov cx, [si+bx]
        mov word [es:di], 0
        mov al, [cs:bx+2]
        mov eax, [ebx]
        int 0x21
        ret
