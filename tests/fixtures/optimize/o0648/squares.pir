# Readable tree sketch (ADR 0009), constructed by ReserveKnownSizeSteps.
export F(n: i32) -> i32[] {
  l: list<i32> = ListNew();
  for (i: i32 = 0; i < n; i = i + 1)
    ListAdd(l, i * i);
  return ListCopyToArray(l);
}
# After: l: list<i32> = ListNew(Max(n, 0));
