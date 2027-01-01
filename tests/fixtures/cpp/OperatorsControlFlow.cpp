
int arithmetic_and_bitwise(int a, int b) {
  int x = +a;
  x = -x;
  x = ~x;
  bool flag = !(a == b) && (a != 0 || b != 0);
  int r = flag ? (a + b) : (a - b);
  r += 3;
  r -= 1;
  r *= 2;
  r /= 2;
  r %= 100;
  r &= 0xFF;
  r |= 0x01;
  r ^= 0x02;
  r <<= 1;
  r >>= 1;
  int post = r++;
  int pre = ++r;
  int dpost = r--;
  int dpre = --r;
  uint32_t neg_u = -static_cast<uint32_t>(5u);
  return x + post + pre + dpost + dpre + (neg_u > 0u ? 1 : 0);
}

int loops_and_switch(int n) {
  int total = 0;
  int i = 0;
  while (i < n) {
    ++i;
    if (i == 2) continue;
    if (i == 7) break;
    total += i;
  }
  int j = 0;
  do {
    total += j;
    j++;
  } while (j < 3);
  for (int k = 0; k < 4; ++k) {
    switch (k) {
      case 0:
      case 1:
        total += 10;
        break;
      case 2:
        total += 20;
        break;
      default:
        total += 30;
        break;
    }
  }
  int assigned = 0;
  int v = (assigned = 5) + assigned;
  return total + v;
}

int empty_for_and_if_constexpr(int x) {
  int acc = 0;
  if constexpr (true) {
    for (;;) {
      acc += x;
      if (acc >= 10) break;
    }
  }
  return acc;
}
