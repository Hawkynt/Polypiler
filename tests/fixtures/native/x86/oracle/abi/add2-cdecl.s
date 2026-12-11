.intel_syntax noprefix
add2_cdecl:
  mov eax, dword ptr [esp+4]
  add eax, dword ptr [esp+8]
  ret
