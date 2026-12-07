/** One method per row of the trap table. */
public final class Traps {

  private Traps() { }

  public static int run(int row) {
    int[] three = new int[3];
    String nothing = row == 3 ? null : "x";
    return switch (row) {
      case 0 -> 1 / (row - row);
      case 1 -> Math.addExact(Integer.MAX_VALUE, 1);
      case 2 -> three[3];
      case 3 -> nothing.length();
      case 4 -> new int[row - 5].length;
      case 5 -> Integer.parseInt("x" + row);
      case 6 -> "abc".charAt(row);
      default -> throw new IllegalStateException("row " + row);
    };
  }

}
