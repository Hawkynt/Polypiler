.intel_syntax noprefix
add3_fastcall:
  mov eax, ecx
  add eax, edx
  add eax, dword ptr [esp+4]
  ret 4
