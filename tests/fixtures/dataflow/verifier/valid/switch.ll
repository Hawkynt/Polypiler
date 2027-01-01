define i32 @pick(i32 %v) {
entry:
  switch i32 %v, label %other [ i32 1, label %one
                                i32 2, label %two
                                i32 -3, label %three ]
one:
  ret i32 10
two:
  ret i32 20
three:
  %x = phi i32 [ %v, %entry ]
  ret i32 %x
other:
  ret i32 0
}
