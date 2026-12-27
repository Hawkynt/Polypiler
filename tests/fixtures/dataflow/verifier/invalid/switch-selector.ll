define i32 @f(double %v) {
entry:
  switch double %v, label %b [ i32 1, label %a ]
a:
  ret i32 1
b:
  ret i32 2
}
