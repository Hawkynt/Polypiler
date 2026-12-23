public static class Unary {
  public static int neg(int a) => -a;
  public static int neg_checked(int a) => checked(-a);
  public static int not(int a) => ~a;
  public static bool logical_not(int a) => !(a < 0);
  public static double neg_f64(int a) => -(double)a;
}
