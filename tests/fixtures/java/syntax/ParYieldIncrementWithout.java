class ParYieldIncrementWithout {
  int f(int k, int yield) {
    return switch (k) { default -> { yield ++yield; } };
  }
}