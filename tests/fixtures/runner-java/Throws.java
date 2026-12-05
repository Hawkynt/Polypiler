/** Throws on odd arguments; the run continues with the next call. */
public final class Throws {

  private Throws() { }

  public static int half(int a) {
    if (a % 2 != 0) throw new IllegalStateException("odd: " + a);
    return a / 2;
  }

}
