public static class Integer {
  public static int add(int a, int b) => a + b;
  public static int sub(int a, int b) => a - b;
  public static int mul(int a, int b) => a * b;
  public static int div(int a, int b) => a / b;
  public static int rem(int a, int b) => a % b;
  public static int and(int a, int b) => a & b;
  public static int or(int a, int b) => a | b;
  public static int xor(int a, int b) => a ^ b;
  public static int shl(int a, int b) => a << b;
  public static int shr(int a, int b) => a >> b;
  public static int shr_logical(int a, int b) => a >>> b;
  public static int add_checked(int a, int b) => checked(a + b);
  public static int sub_checked(int a, int b) => checked(a - b);
  public static int mul_checked(int a, int b) => checked(a * b);
  public static long add_i64(long a, long b) => a + b;
  public static long mul_i64(long a, long b) => a * b;
  public static long div_i64(long a, long b) => a / b;
  public static long rem_i64(long a, long b) => a % b;
  public static long shr_i64(long a, long b) => a >> (int)b;
  public static uint div_u32(uint a, uint b) => a / b;
  public static uint rem_u32(uint a, uint b) => a % b;
  public static uint shr_u32(uint a, uint b) => a >> (int)b;
  public static uint mul_u32(uint a, uint b) => a * b;
}
