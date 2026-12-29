class ErrExplicitArguments {
  <T> void m() { }
  void f() { this.<String>m; }
}
