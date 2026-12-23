class ErrCaseNull {
  int f(Object o) { switch (o) { case null -> { return 0; } default -> { return 1; } } }
}
