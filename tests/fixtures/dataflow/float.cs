public static class Floats {
  public static double add(double a, double b) => a + b;
  public static double div(double a, double b) => a / b;
  public static bool lt(double a, double b) => a < b;
  public static bool eq(double a, double b) => a == b;
  public static double abs(double a, double b) => System.Math.Abs(a);
  public static double max(double a, double b) => System.Math.Max(a, b);
  public static double sqrt(double a, double b) => System.Math.Sqrt(a);
  public static double floor(double a, double b) => System.Math.Floor(a);
  public static int saturate(double a, double b) => (int)a;
}
