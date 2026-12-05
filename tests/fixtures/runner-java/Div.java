/** Integer division truncates toward zero and throws ArithmeticException("/ by zero") on a zero divisor (JLS 15.17.2). */
public final class Div {

  private Div() { }

  public static int div(int a, int b) {
    return a / b;
  }

}
