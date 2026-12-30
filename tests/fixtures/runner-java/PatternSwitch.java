/** A type pattern in a switch: standard from Java 21 (JEP 441), refused at level 17. */
public final class PatternSwitch {

  private PatternSwitch() { }

  public static int sign(int a) {
    Object value = a;
    return switch (value) {
      case Integer i when i > 0 -> 1;
      case Integer i when i < 0 -> -1;
      default -> 0;
    };
  }

}
