public static class Loop {
  public static int sum(int n) {
    var s = 0;
    for (var i = 0; i < n; i++)
      s += i;
    return s;
  }
}
