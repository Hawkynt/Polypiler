public static class Compare {
  public static bool eq(int a, int b) => a == b;
  public static bool eq_u32(uint a, uint b) => a == b;
  public static bool ne(int a, int b) => a != b;
  public static bool ne_u32(uint a, uint b) => a != b;
  public static bool lt(int a, int b) => a < b;
  public static bool lt_u32(uint a, uint b) => a < b;
  public static bool le(int a, int b) => a <= b;
  public static bool le_u32(uint a, uint b) => a <= b;
  public static bool gt(int a, int b) => a > b;
  public static bool gt_u32(uint a, uint b) => a > b;
  public static bool ge(int a, int b) => a >= b;
  public static bool ge_u32(uint a, uint b) => a >= b;
  public static bool logical_and_bool(bool a, bool b) => a && b;
  public static bool logical_or_bool(bool a, bool b) => a || b;
  public static bool eq_bool(bool a, bool b) => a == b;
  public static bool ne_bool(bool a, bool b) => a != b;
}
