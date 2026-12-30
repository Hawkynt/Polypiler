.text
.globl _start
.type _start,@function
_start:
  andl $-16, %esp
  subl $16, %esp
  call polypiler_run_signed
  movl %eax, (%esp)
  call polypiler_run_wrapping
  movl %eax, 4(%esp)
  movl %esp, %ecx
  movl $8, %edx
  movl $1, %ebx
  movl $4, %eax
  int $0x80
  movl $0, %ebx
  movl $1, %eax
  int $0x80
.size _start, . - _start

.globl polypiler_run_signed
.type polypiler_run_signed,@function
polypiler_run_signed:
  pushl %ebp
  movl %esp, %ebp
  subl $8, %esp
  movl $-40, (%esp)
  movl $7, 4(%esp)
  call add_values
  addl $8, %esp
  popl %ebp
  ret
.size polypiler_run_signed, . - polypiler_run_signed

.globl polypiler_run_wrapping
.type polypiler_run_wrapping,@function
polypiler_run_wrapping:
  pushl %ebp
  movl %esp, %ebp
  subl $8, %esp
  movl $2147483647, (%esp)
  movl $1, 4(%esp)
  call add_values
  addl $8, %esp
  popl %ebp
  ret
.size polypiler_run_wrapping, . - polypiler_run_wrapping

.type add_values,@function
add_values:
  pushl %ebp
  movl %esp, %ebp
  movl 8(%ebp), %eax
  addl 12(%ebp), %eax
  popl %ebp
  ret
.size add_values, . - add_values

.section .note.GNU-stack,"",@progbits
