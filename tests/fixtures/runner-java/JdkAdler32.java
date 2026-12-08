/** The JDK's own Adler-32, the cross-check of the hand-written expectations of adler32.vectors.json. */
public final class JdkAdler32 {

  private JdkAdler32() { }

  public static int adler32(byte[] data) {
    java.util.zip.Adler32 checksum = new java.util.zip.Adler32();
    checksum.update(data);
    return (int) checksum.getValue();
  }

}
