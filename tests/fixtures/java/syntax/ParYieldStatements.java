class ParYieldStatements {
  int yield;
  void f() {
    yield++;
    yield--;
    yield = 1;
    this.yield += 2;
  }
}