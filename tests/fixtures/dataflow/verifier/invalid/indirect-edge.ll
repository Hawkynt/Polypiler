define i32 @f(i64 %t, i32 %v) {
entry:
  %p = inttoptr i64 %t to ptr
  indirectbr ptr %p, [ label %a, label %b ]
a:
  %x = phi i32 [ %v, %entry ], [ 1, %entry ]
  ret i32 %x
b:
  ret i32 0
}
