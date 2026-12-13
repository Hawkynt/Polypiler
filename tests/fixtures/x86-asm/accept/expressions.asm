; NASM's operators and number spellings (manual 3.4.1, 3.5).
bits 32
        mov eax, 1 + 2 * 3
        mov eax, (1 + 2) * 3
        mov eax, 1 << 4 | 3
        mov eax, 0xff & ~0x0f
        mov eax, 0f0h ^ 10101010b
        mov eax, 100 / 7 + 100 % 7
        mov eax, -100 // 7 + -100 %% 7
        mov eax, 777o + 777q + 0o17 + 0q17
        mov eax, 0b1010 + 0y11 + 11y
        mov eax, 0d99 + 99d + 0t5 + 5t
        mov eax, 0h1f + 1fx
        mov eax, 1_000_000
        mov eax, 'A'
        mov eax, 'abcd'
        mov eax, !0 + -(-3) + +4
        mov eax, 1 >> 1
