.text
.globl _start
.type _start,@function
_start:
  movabsq $0xffffffffffffffff, %rax
  movabsq $0x1234567880000001, %rdi
  movabsq $0x1122334455667788, %r8
  pushq $0x202
  popfq
  jmp snippet

capture:
  movq %rax, dump(%rip)
  movq %rdi, dump+8(%rip)
  movq %r8, dump+16(%rip)
  pushfq
  popq dump+24(%rip)
  cld
  movl $1, %eax
  movl $1, %edi
  leaq dump(%rip), %rsi
  movl $32, %edx
  syscall
  movl $60, %eax
  xorl %edi, %edi
  syscall
.size _start, . - _start

.section .snippet,"ax",@progbits
.type snippet,@function
snippet:
  movl %edi, %eax
  stc
  std
.size snippet, . - snippet
  jmp capture

.bss
.balign 8
dump:
  .zero 32
.section .note.GNU-stack,"",@progbits
