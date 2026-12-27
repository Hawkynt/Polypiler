define i32 @f(i32 %a) {
entry:
  br i32 %a, label %b, label %b
b:
  ret i32 %a
}
