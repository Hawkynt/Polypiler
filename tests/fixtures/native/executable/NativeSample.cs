public static class NativeSample {
  public static int Add(int a, int b) => unchecked(a + b);
  public static int Run() => Add(20, 22);
}
