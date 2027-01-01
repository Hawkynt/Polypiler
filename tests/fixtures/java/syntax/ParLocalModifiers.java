class ParLocalModifiers {
  void f() {
    final @Deprecated class D { }
    @java.lang.Deprecated(since = "1") abstract class E { }
    static int x;
  }
}