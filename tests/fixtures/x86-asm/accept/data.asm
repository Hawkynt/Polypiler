; Data directives, equ, times and the location counters.
bits 32
org 0x1000
section .text
start:  jmp short past
message: db "Hello, world", 13, 10, 0
length  equ $ - message
quote:  db 'say "hi"', 0
words:  dw 1, 0xffff, -1, 'ab'
dwords: dd length, message, $$, start + 4
quads:  dq 0x123456789abcdef0, 1,
        times 3 db 0x90
        times 2 nop
        align 4
        align 8, db 0
past:   ret
section .bss
buffer: resb 64
table:  resd 16
