// Semantic errors only: javac's parser accepts every one of these; entering and attribution refuse them.
class Semantic {
  int typeMismatch = "text";
  void undefined() { missing(); unknownVariable++; }
  int noReturn() { }
  void duplicate() { int a = 1; int a = 2; }
  void unreachable() { return; int b = 0; }
  void breakOutside() { break; }
  static void staticThis() { this.toString(); }
  abstract final void conflicting();
  void wrongCall() { "s".noSuchMethod(); }
  void assignToLiteral() { int c; (c) = 1; }
}
