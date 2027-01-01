public final class BrokenTypes {

  public static int add(int a, int b) {
    int x = 1L;
    return a + b + x;
  }

}
