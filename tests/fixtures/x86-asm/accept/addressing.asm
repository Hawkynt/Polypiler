; The normal forms of memory operands (manual 3.3).
bits 32
        mov eax, [ebx+ecx*1]
        mov eax, [ebx+ecx*2+0]
        mov eax, [ecx*4+ebx]
        mov eax, [2*ecx+ebx+8-8]
        mov eax, [eax*3]
        mov eax, [eax*5+4]
        mov eax, [eax*9]
        mov eax, [eax+esp]
        mov eax, [esp]
        mov eax, [ebx+ecx]
        mov eax, [0x1000]
        mov eax, [ds:0x1000]
        mov eax, [fs:eax+4]
        mov eax, [ebx+label-4]
label:  ret
