; The alternate condition mnemonics of the SDM.
bits 32
top:    jz top
        jnz top
        jc top
        jnc top
        jnae top
        jnbe top
        jpe top
        jpo top
        jnge top
        jnle top
        setnz al
        setc bl
        cmovz eax, ebx
        cmovnc ecx, edx
        loopz top
        loopnz top
        sal eax, 1
        shl eax, cl
