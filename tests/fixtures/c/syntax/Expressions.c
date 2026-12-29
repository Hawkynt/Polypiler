/* The expression grammar: every operator at its level, the unary and postfix forms and the primaries. */
struct P { int x, y; struct P *next; };
int values[8];
int call(int a, int b) { return a + b; }
void expressions(void) {
  int a = 1, b = 2, c = 3, *p = &a;
  struct P s = { 1, 2, 0 }, *ps = &s;
  double d = 0.5;
  a = b + c * a - b / c % 2;
  a = b << 2 >> 1;
  a = b < c, a = b > c, a = b <= c, a = b >= c;
  a = b == c != a;
  a = b & c ^ a | b;
  a = b && c || !a;
  a = b ? c : a ? b : c;
  a += 1; a -= 1; a *= 2; a /= 2; a %= 3; a <<= 1; a >>= 1; a &= 7; a |= 8; a ^= 1;
  a = -b + +c - ~a;
  a = *p + values[2] + call(a, b) + s.x + ps->y + ps->next[0].x;
  a++; a--; ++a; --a;
  p = &values[1];
  a = sizeof a + sizeof(int) + sizeof(int[3]) + sizeof (a) + _Alignof(double);
  a = (int)d + (int)(long)d;
  p = (int[]){ 1, 2, 3 };
  s = (struct P){ .x = 1, .y = 2 };
  a = _Generic(d, int: 1, double: 2, default: 0);
  a = 'a' + L'b' + u'c' + U'd' + '\n' + '\x41' + '\101' + 'ab';
  const char *t = "con" "cat" "enation";
  const char *t2 = u8"utf8" "plain";
  const int *t3 = (const int *)L"" "wide";
  (void)t3;
  d = 1.0 + 2. + .5 + 1e10 + 1.5e-3 + 0x1p3 + 0x1.8p-1 + 1.f + 2.0L;
  a = 077 + 0xFFu + 10UL + 1LL + 2ull + 0;
  a = (a, b, c);
  a = ((((a))));
  (void)t; (void)t2;
}
