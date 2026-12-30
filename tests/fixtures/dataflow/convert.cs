public static class Conversions {
  public static long widen(long a) => (long)(int)a;
  public static int narrow_checked(long a) => checked((int)a);
  public static byte to_byte(long a) => (byte)a;
  public static uint to_unsigned(long a) => (uint)a;
  public static double to_double(long a) => (double)a;
  public static float to_single(long a) => (float)a;
}
