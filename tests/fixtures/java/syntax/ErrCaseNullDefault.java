class ErrCaseNullDefault {
  int f(Object o) { return switch (o) { case null, default -> 0; }; }
}
