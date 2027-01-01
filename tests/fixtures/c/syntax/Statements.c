/* The statements: selection, iteration, jumps, labels and blocks. */
int statements(int n) {
  int total = 0;
  if (n > 0) total = 1;
  if (n > 1) total = 2; else if (n > 2) total = 3; else total = 4;
  if (n) if (n > 5) total = 5; else total = 6;
  switch (n) {
  case 0:
    total += 1;
  case 1:
  case 2: {
    total += 2;
    break;
  }
  default:
    total = 0;
  }
  while (n-- > 0) total++;
  do total--; while (total > 100);
  for (int i = 0; i < n; i++) total += i;
  for (total = 0; total < 3; ) total++;
  for (;;) break;
  for (int i = 0, j = 1; i < j; i++, j--) continue;
  goto done;
  ;
  {
    {
      ;
    }
  }
done:
  return total;
}
void returns(void) {
  return;
}
