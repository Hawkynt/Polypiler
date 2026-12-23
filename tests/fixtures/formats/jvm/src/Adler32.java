package fixtures;

/** Adler-32 as RFC 1950 section 9 defines it: two sums modulo 65521 over the bytes. */
public final class Adler32 {

  private static final int MODULUS = 65521;

  private Adler32() { }

  public static int compute(byte[] data) {
    int a = 1, b = 0;
    for (byte value : data) {
      a = (a + (value & 0xFF)) % MODULUS;
      b = (b + a) % MODULUS;
    }
    return (b << 16) | a;
  }

}
