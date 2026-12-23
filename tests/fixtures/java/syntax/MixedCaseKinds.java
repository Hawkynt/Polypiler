class MixedCaseKinds {
  void f(int a) {
    switch (a) {
      case 1 -> { }
      case 2: break;
    }
  }
}
