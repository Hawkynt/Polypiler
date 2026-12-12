bits 32
first   nop
second: nop
..@local: nop
$eax:   nop
        jmp $eax
.a:     jmp .a
next:
.a:     jmp .a
        jmp eax.a
        jmp next.a
        jmp ..@local
