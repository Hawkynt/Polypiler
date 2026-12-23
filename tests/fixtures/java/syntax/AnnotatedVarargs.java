// Annotations on the ellipsis of a variable arity parameter (JLS 8.4.1).
class AnnotatedVarargs {
  @interface A { }
  void f(Object @A ... rest) { }
  record R(int @A ... values) { }
}
