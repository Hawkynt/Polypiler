define i32 @dead() {
entry:
  ret i32 0
a:
  %y = add i32 %x, 1
  br label %b
b:
  %x = add i32 1, 2
  br label %a
}
