/** Adler-32 of RFC 1950, section 8.2: two sums modulo 65521 over the bytes as unsigned values. */
public final class Adler32Fixture {

  private static final int MOD = 65521;

  private Adler32Fixture() { }

  public static int adler32(byte[] data) {
    int a = 1;
    int b = 0;
    for (byte value : data) {
      a = (a + (value & 0xFF)) % MOD;
      b = (b + a) % MOD;
    }
    return b << 16 | a;
  }

}
