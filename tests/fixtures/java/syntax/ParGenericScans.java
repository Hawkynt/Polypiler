class ParGenericScans {
  @interface A { }
  void f(int a, int b, int c, int d) {
    a<@A b> d;
    a < ? extends b > d;
    a < ? super b > d;
    a < b.c<d>> e;
    a<b<c>, d> e;
    a<int[]> e;
  }
}