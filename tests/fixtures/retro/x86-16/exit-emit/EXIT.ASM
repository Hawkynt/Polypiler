; The DOS COM exit stub of a declared status: nasm -f bin -DSTATUS=42 EXIT.ASM -o EXIT.COM
cpu 8086
bits 16
org 0x100

%ifndef STATUS
  %error "define STATUS, the exit status from 0 to 255"
%endif

mov ax,0x4c00 | STATUS
int 0x21
