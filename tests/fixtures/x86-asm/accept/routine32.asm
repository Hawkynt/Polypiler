; A 32-bit routine: labels, local labels, memory operands and a string instruction.
bits 32
section .text
global copy_words

copy_words:
        push ebp
        mov ebp, esp
        push esi
        push edi
        mov esi, [ebp+8]                ; source
        mov edi, [ebp+12]               ; destination
        mov ecx, [ebp+16]               ; count
        cld
        rep movsd
.done:  pop edi
        pop esi
        leave
        ret

sum:    xor eax, eax
        mov edx, [esp+4]
        mov ecx, [esp+8]
.loop:  add eax, [edx+ecx*4-4]
        dec ecx
        jnz .loop
        ret
