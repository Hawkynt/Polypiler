class ErrComponentPatternName {
  record P(int x) { }
  boolean f(Object o) { return o instanceof P(int); }
}
