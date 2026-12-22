// Expressions: every operator at its level, casts, lambdas, method references and creations.
import java.util.*;
import java.util.function.*;

class Expressions {
  int x, y, z;
  int[] a = new int[4];
  Object o = "o";
  boolean b, c;

  void operators() {
    x = y + z * 2 - (x / 3) % 4;
    x = y << 2 | z >> 1 & x >>> 3 ^ ~y;
    b = x < y && y <= z || x > z && !(y >= x) || x == y != c;
    b = o instanceof String;
    b = o instanceof String s && s.isEmpty();
    b = o instanceof final CharSequence cs;
    x = b ? y : c ? z : 0;
    x += 1; x -= 1; x *= 2; x /= 2; x %= 3;
    x &= 1; x |= 2; x ^= 3; x <<= 1; x >>= 1; x >>>= 1;
    x = y = z = 0;
    x++; ++x; x--; --x;
    x = -y + +z - -x + - -y;
    a[0] = a[1]++ + --a[2];
    x = (x) * y;
    x = (int) x * y;
    x = (b & c) ? 1 : 0;
    x = (x) - y;
    x = (int) -y;
    x = (int) (long) +y;
    o = (Object) (String) "s";
    o = (Runnable & java.io.Serializable) () -> { };
    o = (Comparable<String>) "s";
    o = (List<? extends Number>[]) null;
    double d = (double) x / 2;
    char ch = (char) ('a' + 1);
    long l = (long) ~x;
    b = (boolean) !b;
  }

  void lambdas() {
    Runnable r = () -> { };
    Function<Integer, Integer> f = v -> v + 1;
    BiFunction<Integer, Integer, Integer> g = (p, q) -> p * q;
    BiFunction<Integer, Integer, Integer> h = (Integer p, Integer q) -> { return p - q; };
    BiFunction<Integer, Integer, Integer> k = (var p, var q) -> p;
    BiFunction<Integer, Integer, Integer> m = (final Integer p, @Deprecated Integer q) -> p;
    Supplier<Supplier<String>> nested = () -> () -> "deep";
    Function<int[], Integer> length = arr -> arr.length;
  }

  void references() {
    Function<String, Integer> p = Integer::parseInt;
    Supplier<String> s = "x"::toUpperCase;
    Supplier<List<String>> n = ArrayList::new;
    Function<Integer, int[]> arr = int[]::new;
    Function<List<String>, Integer> size = List<String>::size;
    Supplier<String> sup = super::toString;
    Supplier<String> self = this::toString;
    Function<Object, String> gen = String::<Object>valueOf;
    Supplier<String> q = Expressions.super::toString;
  }

  void creations() {
    int[][] grid = new int[3][];
    int[][] filled = {{1}, {2, 3}};
    Object[] objects = new Object[] {"a", 1};
    String[][] names = new String[2][3];
    List<String> list = new ArrayList<>();
    Map<String, List<Integer>> map = new HashMap<String, List<Integer>>();
    Runnable anon = new Runnable() {
      public void run() { }
    };
    Expressions.Inner inner = this.new Inner();
    Comparator<String> cmp = new Comparator<>() {
      public int compare(String l, String r) { return 0; }
    };
    Class<?> c1 = int.class, c2 = String[].class, c3 = void.class, c4 = int[][].class;
    List<String> e = Collections.<String>emptyList();
    String t = this.<String>id("t");
    int len = new int[] {1, 2}.length;
    String str = new String("x").trim();
  }

  <T> T id(T t) { return t; }

  class Inner { }

  int switches(int v, String s) {
    int r = switch (v) {
      case 1, 2 -> 10;
      case 3 -> { int w = v * 2; yield w; }
      default -> throw new IllegalStateException();
    };
    r += switch (s) {
      case "a":
        yield 1;
      case "b", "c":
      default:
        yield 2;
    };
    return r;
  }

  void calls() {
    System.out.println(String.format("%d", x));
    this.calls();
    Expressions.this.x = 1;
    new Expressions().calls();
    id(id(1)).hashCode();
    a.clone();
    ((Runnable) () -> { }).run();
  }
}
