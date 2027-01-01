class ParLocalNonSealed {
  interface I { }
  void f() {
    non-sealed class C implements I { }
  }
}