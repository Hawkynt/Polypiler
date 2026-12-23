package fixtures;

/** A division whose divisor comes from the caller: 0 throws ArithmeticException. */
public final class Throws {

  private Throws() { }

  public static int div(int dividend, int divisor) {
    return dividend / divisor;
  }

}
