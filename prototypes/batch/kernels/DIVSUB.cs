public static class Kernel {
  public static uint Add(uint a, uint b) => checked(a + b);
  public static uint Sub(uint a, uint b) => checked(a - b);
  public static uint Div(uint a, uint b) => a / b;
}
