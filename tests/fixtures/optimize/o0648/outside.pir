# Readable tree sketch (ADR 0009), constructed by ReserveKnownSizeSteps.
export F(a: i32[]) -> i32[] {
  n: i32 = a[0];
  l: list<i32> = ListNew();
  for (i: i32 = 0; i < n; i = i + 1)
    ListAdd(l, a[i + 1]);
  return ListCopyToArray(l);
}
# After: l: list<i32> = ListNew(Min(Max(n, 0), 65536));
