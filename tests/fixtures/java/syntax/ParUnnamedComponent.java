class ParUnnamedComponent {
  record P(int x, int y) { }
  boolean f(Object o) { return o instanceof P(_, int y); }
}