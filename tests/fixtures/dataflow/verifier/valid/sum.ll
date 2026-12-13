define i32 @sum(i32 %n) {
entry:
  br label %loop
loop:
  %i = phi i32 [ 0, %entry ], [ %i2, %body ]
  %s = phi i32 [ 0, %entry ], [ %s2, %body ]
  %c = icmp slt i32 %i, %n
  br i1 %c, label %body, label %exit
body:
  %s2 = add i32 %s, %i
  %i2 = add i32 %i, 1
  br label %loop
exit:
  %r = phi i32 [ %s, %loop ]
  ret i32 %r
}
