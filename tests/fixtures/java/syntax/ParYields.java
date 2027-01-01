class ParYields {
  int f(int k, int x, boolean b, int[] a) {
    return switch (k) {
      case 0 -> { yield x; }
      case 1 -> { yield 1; }
      case 2 -> { yield 1.5 > x ? 1 : 0; }
      case 3 -> { yield 'c'; }
      case 4 -> { yield "s".length(); }
      case 5 -> { yield """
          t""".length(); }
      case 6 -> { yield new int[] { 1 }[0]; }
      case 7 -> { yield this.hashCode(); }
      case 8 -> { yield (x); }
      case 9 -> { yield !b ? 1 : 0; }
      case 10 -> { yield ~x; }
      case 11 -> { yield +x; }
      case 12 -> { yield -x; }
      case 13 -> { yield ++x; }
      case 14 -> { yield --x; }
      case 15 -> { yield switch (x) { default -> 0; }; }
      default -> { yield a.length; }
    };
  }
}