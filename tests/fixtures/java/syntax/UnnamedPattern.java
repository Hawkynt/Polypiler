class UnnamedPattern {
  record P(int x, int y) { }
  int f(Object o) {
    return o instanceof P(int x, _) ? x : 0;
  }
}
