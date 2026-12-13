define i32 @guard(i1 %c) {
entry:
  br i1 %c, label %ok, label %fail
ok:
  ret i32 1
fail:
  unreachable
}
