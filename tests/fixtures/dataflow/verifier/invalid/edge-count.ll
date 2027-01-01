define i32 @f() {
entry:
  br label %exit
exit:
  %r = phi i32 [ 1, %entry ], [ 2, %entry ]
  ret i32 %r
}
