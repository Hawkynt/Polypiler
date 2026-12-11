namespace Fixtures;

/// <summary>Adler-32 as RFC 1950 section 9 defines it: two sums modulo 65521 over the bytes.</summary>
public static class Adler32 {

  private const uint Modulus = 65521;

  public static uint Compute(byte[] data) {
    uint a = 1, b = 0;
    foreach (var value in data) {
      a = (a + value) % Modulus;
      b = (b + a) % Modulus;
    }

    return (b << 16) | a;
  }

}
