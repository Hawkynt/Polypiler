define i32 @f(i32 %v) {
entry:
  switch i32 %v, label %b [ i32 1, label %a
                            i32 1, label %b ]
a:
  ret i32 1
b:
  ret i32 2
}
