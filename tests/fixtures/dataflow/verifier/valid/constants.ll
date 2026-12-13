define i32 @constants(i1 %c) {
entry:
  br i1 %c, label %a, label %b
a:
  %x = add i32 7, 1
  br label %join
b:
  %y = mul i32 7, 7
  br label %join
join:
  %r = phi i32 [ %x, %a ], [ %y, %b ]
  %z = add i32 %r, 7
  ret i32 %z
}
