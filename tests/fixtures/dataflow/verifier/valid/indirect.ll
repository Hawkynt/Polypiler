define i32 @indirect(i64 %t, i32 %v) {
entry:
  %p = inttoptr i64 %t to ptr
  indirectbr ptr %p, [ label %a, label %b ]
a:
  %x = phi i32 [ %v, %entry ]
  ret i32 %x
b:
  ret i32 0
}
