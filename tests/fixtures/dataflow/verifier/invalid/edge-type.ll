define i32 @f(i64 %a) {
entry:
  br label %exit
exit:
  %r = phi i32 [ %a, %entry ]
  ret i32 %r
}
