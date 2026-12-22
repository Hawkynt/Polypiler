int a[3] = { [1] 2 };
int f(int x) { return x ?: 1; }
int g(void) { return sizeof (int){1} + _Alignof (int){1}; }
