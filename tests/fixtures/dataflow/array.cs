public static class Arrays {
  public static int at(int[] a, int i) => a[i];
  public static int put(int[] a, int i) {
    a[i] = 42;
    return a[i];
  }
  public static int swap_first(int[] a, int i) {
    var x = a[0];
    var y = a[i];
    a[0] = y;
    a[i] = x;
    return a[0];
  }
}
