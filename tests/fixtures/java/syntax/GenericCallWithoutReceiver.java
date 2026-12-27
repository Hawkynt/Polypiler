class GenericCallWithoutReceiver {
  <T> void g() { }
  void f() {
    <String>g();
  }
}
