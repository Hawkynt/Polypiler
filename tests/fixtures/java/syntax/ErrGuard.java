class ErrGuard {
  int f(Integer o) { return switch (o) { case 1 when o > 0 -> 0; default -> 1; }; }
}
