define void @unresolved(i64 %t) {
entry:
  %p = inttoptr i64 %t to ptr
  indirectbr ptr %p, []
}
