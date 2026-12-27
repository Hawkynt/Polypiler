public static class Switch {
  public static int pick(int v) {
    switch (v) {
      case 1: return 10;
      case 2: return 20;
      case -3: return v;
      default: return 0;
    }
  }
}
