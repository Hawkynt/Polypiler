// Showcase: User-Defined Addition
// Category: Types & Data
// Summary: The selected addition overload on a value struct is translated as a typed function call.
public readonly struct Money {
  public readonly int Cents;
  public Money(int cents) => this.Cents = cents;
  public static Money operator +(Money a, Money b) => new(a.Cents + b.Cents);
}

public static class OperatorOverloading {
  public static int Total(int a, int b) => (new Money(a) + new Money(b)).Cents;
}
