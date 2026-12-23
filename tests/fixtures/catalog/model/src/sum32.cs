namespace Polypiler.Fixtures.Catalog;

/// <summary>The catalogue model's demo algorithm (#291): the sum of the bytes modulo 2^32.</summary>
public static class Sum32 {

  /// <summary>The sum of the bytes, wrapping at 2^32.</summary>
  public static uint Compute(byte[] bytes) {
    var sum = 0u;
    foreach (var value in bytes)
      sum = unchecked(sum + value);
    return sum;
  }

}
