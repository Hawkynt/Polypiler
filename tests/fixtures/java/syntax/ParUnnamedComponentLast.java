class ParUnnamedComponentLast {
  record P(int x, int y) { }
  boolean f(Object o) { return o instanceof P(int x, _); }
}