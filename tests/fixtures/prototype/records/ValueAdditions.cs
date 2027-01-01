namespace Polypiler.Fixtures.Prototype;

public readonly struct Amount {
  public readonly int Cents;
  public Amount(int cents) => this.Cents = cents;
  public static Amount operator +(Amount left, Amount right)
    => new(unchecked(left.Cents + right.Cents));

  public static int operator +(Amount left, int right) {
    ValueAdditions.Trace = ValueAdditions.Trace * 10 + 3;
    return left.Cents + right;
  }
}

public static class ValueAdditions {
  internal static int Trace;

  private static int Mark(int value) {
    Trace = Trace * 10 + value;
    return value;
  }

  public static int Total(int a, int b) => (new Amount(a) + new Amount(b)).Cents;

  public static int Ordered() {
    Trace = 0;
    var added = new Amount(Mark(1)) + Mark(2);
    return Trace + added - 3;
  }
}
