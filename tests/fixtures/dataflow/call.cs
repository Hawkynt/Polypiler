public static class Calls {
  public static long square(long x) => x * x;
  public static long sum_of_squares(long a, long b) => square(a) + square(b);
  public static long fact(long n) => n <= 1 ? 1 : n * fact(n - 1);
}
