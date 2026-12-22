class ParLocalSealed {
  void f() {
    final sealed @Deprecated interface I permits C { }
  }
}