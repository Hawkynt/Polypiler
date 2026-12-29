class ParCastIntersections {
  int f(boolean a, boolean b, boolean c, Object o) {
    boolean d = (a & b & c);
    Object e = (Runnable & java.io.Serializable & Cloneable) () -> { };
    return (a & b) ? 1 : 0;
  }
}