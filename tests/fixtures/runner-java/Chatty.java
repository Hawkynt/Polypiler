/** Prints to standard output, which is the driver's protocol channel. */
public final class Chatty {

  private Chatty() { }

  public static int id(int a) {
    System.out.println("hello");
    return a;
  }

}
