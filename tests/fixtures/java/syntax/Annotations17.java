// Annotations of every kind on types, parameters and packages of declarations.
@Deprecated
@SuppressWarnings(value = {"a", "b"})
final class Annotations17<@Deprecated T> {
  @java.lang.Deprecated(since = "1", forRemoval = false) int field;
  java.util.@Deprecated List<@Deprecated String> typed;
  String[] @Deprecated [] dims;
  void f(@Deprecated final int a) throws @Deprecated Exception {
    @Deprecated int local = 0;
    @SuppressWarnings("unused") final class Local { }
  }
}
