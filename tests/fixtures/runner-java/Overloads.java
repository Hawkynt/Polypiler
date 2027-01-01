/** Two overloads with one parameter each: the export Overloads.f is ambiguous. */
public final class Overloads {

  private Overloads() { }

  public static int f(int a) { return a; }

  public static long f(long a) { return a; }

  public static int g(int a, int b) { return a + b; }

}
