define i32 @f(i32 %a) {
entry:
  %c = icmp slt i32 %a, 0
  br i1 %c, label %again, label %done
again:
  br label %entry
done:
  ret i32 %a
}
