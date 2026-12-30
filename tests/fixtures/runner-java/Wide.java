/** Every row of the derivation table, passed through unchanged or summed. */
public final class Wide {

  public record Point(int x, long y, String label) { }

  public enum Colour { RED, GREEN, BLUE }

  private Wide() { }

  public static byte i8(byte a) { return a; }

  public static short i16(short a) { return a; }

  public static int i32(int a) { return a; }

  public static long i64(long a) { return a; }

  public static boolean flag(boolean a) { return a; }

  public static char unit(char a) { return a; }

  public static float f32(float a) { return a; }

  public static double f64(double a) { return a; }

  public static byte[] bytes(byte[] a) { return a; }

  public static short[] shorts(short[] a) { return a; }

  public static int[] ints(int[] a) { return a; }

  public static long[] longs(long[] a) { return a; }

  public static boolean[] flags(boolean[] a) { return a; }

  public static char[] chars(char[] a) { return a; }

  public static float[] floats(float[] a) { return a; }

  public static double[] doubles(double[] a) { return a; }

  public static String text(String a) { return a; }

  public static Point point(Point a) { return a; }

  public static Colour colour(Colour a) { return a; }

  public static int sum(int[] a) {
    int total = 0;
    for (int value : a) total += value;
    return total;
  }

  /** Doubles every element in place; the array after the call belongs to the contract only when the signature says inout. */
  public static void twice(int[] a) {
    for (int i = 0; i < a.length; ++i) a[i] *= 2;
  }

  public static int[] maybe(int[] a) {
    return a.length == 0 ? null : a;
  }

}
