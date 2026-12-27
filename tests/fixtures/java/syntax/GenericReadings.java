// Statements javac reads as declarations of parameterized types, and expressions where it does not.
class GenericReadings {
  void f(int a, int b, int c, int d) {
    a < b, c > d;
    a < b.c > d;
    a < b[] > d;
    a < ? > d;
    a < int > d;
    a<b<c>> d;
    boolean e = a < b, g = c > d;
    take(a < b, c > d);
  }

  void take(boolean x, boolean y) { }
}
