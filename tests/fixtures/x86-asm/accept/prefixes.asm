bits 32
        rep stosd
        repe cmpsb
        repz scasw
        repne scasb
        repnz lodsb
        lock add [eax], ebx
        lock xadd [ecx], edx
        rep
        stosb
