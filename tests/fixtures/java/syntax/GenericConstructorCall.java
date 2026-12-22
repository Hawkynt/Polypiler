class GenericConstructorCall {
  <T> GenericConstructorCall(T t) { }
  GenericConstructorCall() { <String>this("s"); }
}
