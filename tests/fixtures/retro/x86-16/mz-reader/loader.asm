; Original DOS MZ reader fixtures (LGPL-3.0-or-later).
; Assemble each variant with NASM:
;   nasm -f bin -DSWAP    loader.asm -o SWAP.EXE
;   nasm -f bin -DFULL    loader.asm -o FULL.EXE
;   nasm -f bin -DPAGE2   loader.asm -o PAGE2.EXE
;   nasm -f bin -DOVR     loader.asm -o OVR.EXE
;   nasm -f bin -DOVRCTRL loader.asm -o OVRCTRL.EXE

bits 16

%ifdef SWAP
  db 'Z', 'M'
  dw 37, 1, 0, 2, 0x0011, 0xFFFF, 1, 0x0100, 0, 0, 0, 0x001C, 0
  dd 0
  mov ax, 0x4C2A
  int 0x21
%elifdef FULL
  db 'M', 'Z'
  dw 0, 1, 0, 2, 0x0011, 0xFFFF, 0x001E, 0x0100, 0, 0, 0, 0x001C, 0
  dd 0
  mov ax, 0x4C2A
  int 0x21
  times 475 nop
%elifdef PAGE2
  db 'M', 'Z'
  dw 1, 2, 0, 2, 0x0011, 0xFFFF, 0x001F, 0x0100, 0, 0, 0, 0x001C, 0
  dd 0
  mov ax, 0x4C2A
  int 0x21
  times 476 nop
%elifdef OVR
  db 'M', 'Z'
  dw 50, 1, 0, 2, 0x0011, 0xFFFF, 2, 0x0100, 0, 0, 0, 0x001C, 0
  dd 0
  cmp byte [cs:0x0012], 0x2A
  jne short .failed
  mov ax, 0x4C2A
  int 0x21
.failed:
  mov ax, 0x4C01
  int 0x21
  db 0x2A, 0x55, 0xAA
%elifdef OVRCTRL
  db 'M', 'Z'
  dw 50, 1, 0, 2, 0x0011, 0xFFFF, 2, 0x0100, 0, 0, 0, 0x001C, 0
  dd 0
  cmp byte [cs:0x0012], 0x2A
  jne short .failed
  mov ax, 0x4C2A
  int 0x21
.failed:
  mov ax, 0x4C01
  int 0x21
  db 0x01, 0x55, 0xAA
%else
  %error "Define one of SWAP, FULL, PAGE2, OVR or OVRCTRL."
%endif
