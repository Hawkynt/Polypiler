package fixtures;

/** One identity method per supported parameter kind, and the shapes the harness refuses. */
public final class Kinds {

  private Kinds() { }

  public static boolean bool(boolean value) { return value; }
  public static byte i8(byte value) { return value; }
  public static char char16(char value) { return value; }
  public static short i16(short value) { return value; }
  public static int i32(int value) { return value; }
  public static long i64(long value) { return value; }
  public static float f32(float value) { return value; }
  public static double f64(double value) { return value; }

  public static boolean[] bools(boolean[] value) { return value.clone(); }
  public static byte[] i8s(byte[] value) { return value.clone(); }
  public static char[] char16s(char[] value) { return value.clone(); }
  public static short[] i16s(short[] value) { return value.clone(); }
  public static int[] i32s(int[] value) { return value.clone(); }
  public static long[] i64s(long[] value) { return value.clone(); }
  public static float[] f32s(float[] value) { return value.clone(); }
  public static double[] f64s(double[] value) { return value.clone(); }

  public static void increment(byte[] data) {
    for (int index = 0; index < data.length; ++index)
      ++data[index];
  }

  public static int length(String text) { return text.length(); }

  public static int rows(int[][] matrix) { return matrix.length; }

  public static void spin() {
    while (true) {
      Thread.onSpinWait();
    }
  }

  /** An instance method, which the harness refuses. */
  public int next(int value) { return value + 1; }

}
