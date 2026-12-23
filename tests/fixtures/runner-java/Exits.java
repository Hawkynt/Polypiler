/** Ends the JVM while the class is initialised, before any call returns. */
public final class Exits {

  static {
    System.exit(3);
  }

  private Exits() { }

  public static int id(int a) { return a; }

}
