.text
.globl _start
.type _start,@function
_start:
  xorl %ebp, %ebp
  andq $-16, %rsp
  call polypiler_run
  movl %eax, %edi
  movl $60, %eax
  syscall
.size _start, . - _start

.balign 16, 0xcc
.type add_values,@function
add_values:
  pushq %rbp
  movq %rsp, %rbp
  movl %edi, -4(%rbp)
  movl %esi, -8(%rbp)
  movl -4(%rbp), %eax
  addl -8(%rbp), %eax
  popq %rbp
  ret
.size add_values, . - add_values

.balign 16, 0xcc
.type run_values,@function
run_values:
  pushq %rbp
  movq %rsp, %rbp
  movl $20, %edi
  movl $22, %esi
  call add_values
  popq %rbp
  ret
.size run_values, . - run_values

.balign 16, 0xcc
.globl polypiler_run
.type polypiler_run,@function
polypiler_run:
  pushq %rbp
  movq %rsp, %rbp
  call run_values
  popq %rbp
  ret
.size polypiler_run, . - polypiler_run

.section .note.GNU-stack,"",@progbits
