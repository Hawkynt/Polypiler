// Generics: bounds, wildcards, nested closing angles, generic constructors and calls; shifts beside them.
import java.util.*;

class Generics<A, B extends List<A>, C extends Comparable<? super C> & java.io.Serializable> {
  Map<String, Map<String, List<Integer>>> deep;
  List<List<List<String>>> deeper = new ArrayList<List<List<String>>>();
  List<? extends Number> upper;
  List<? super Integer> lower;
  List<?> any;
  List<int[]> arrays;
  Map.Entry<String, Integer> entry;
  java.util.List<java.lang.String> qualified;

  <T> Generics(T seed) { }

  <T extends Comparable<T>> T max(T a, T b) { return a.compareTo(b) >= 0 ? a : b; }

  void shifts(int a, int b, boolean less, boolean more) {
    int c = a >> b, d = a >>> b, e = a << b;
    c >>= 1; d >>>= 2;
    boolean r = a < b == b > a;
    boolean comparisons = (a < b) == (b > a);
    take(a < b, b > a);
    take(less, a >= b);
    List<List<String>> list = new ArrayList<>();
    Map<String, List<Integer>> map = Collections.<String, List<Integer>>emptyMap();
    Generics<String, List<String>, Integer> self = new Generics<>("s");
    Generics.<Integer>helper();
  }

  static <T> void helper() { }

  void take(boolean x, boolean y) { }
}
