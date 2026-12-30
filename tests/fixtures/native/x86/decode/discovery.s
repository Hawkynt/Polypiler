.text
.globl entry, leaf
.type entry,@function
entry:
  call leaf
  ret
.size entry, .-entry
.type leaf,@function
leaf:
  movl $42, %eax
  ret
.size leaf, .-leaf
