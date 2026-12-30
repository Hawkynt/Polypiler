namespace Fixtures;

/// <summary>A division whose divisor comes from the caller: 0 throws DivideByZeroException.</summary>
public static class Throws {

  public static int Div(int dividend, int divisor) => dividend / divisor;

}
