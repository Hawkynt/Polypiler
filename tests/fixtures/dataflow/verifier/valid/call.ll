define i32 @add2(i32 %a, i32 %b) {
entry:
  %r = add i32 %a, %b
  ret i32 %r
}

define i32 @caller(i32 %x) {
entry:
  %y = call i32 (i32, i32) @add2(i32 %x, i32 1)
  ret i32 %y
}
