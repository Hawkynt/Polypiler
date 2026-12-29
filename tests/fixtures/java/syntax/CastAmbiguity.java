// The casts and the parenthesized operands of JLS 15.16, which the trees of the tests record.
class CastAmbiguity {
  int f(int x, int y, Object o, boolean a, boolean b, int c) {
    int p = (x) * y;
    int q = (int) (o.hashCode());
    int r = (x) - y;
    int s = (int) x * y;
    int t = (a & b) ? 1 : 0;
    Object u = (Runnable & java.io.Serializable) () -> { };
    return (x) + (int) +y;
  }
}
