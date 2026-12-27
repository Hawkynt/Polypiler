class ErrInnerCreator {
  class Inner { }
  Object f() { return this.new 5(); }
}
