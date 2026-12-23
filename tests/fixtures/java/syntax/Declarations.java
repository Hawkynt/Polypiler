// Declarations: a package, imports, every kind of type and member the grammar reads.
package org.example.syntax;

import java.util.*;
import java.util.function.Function;
import static java.lang.Math.max;
import static java.lang.Math.*;

@SuppressWarnings({"unchecked", "rawtypes"})
public abstract class Declarations<T extends Comparable<? super T>> implements Comparable<Declarations<T>>, java.io.Serializable {

  private static final long serialVersionUID = 1L;
  protected transient volatile int counter, other = 2, matrix[][];
  public int[] numbers = {1, 2, 3,}, empty = {};
  static int shared;
  final T value;

  static {
    shared = 42;
  }

  {
    counter = 1;
  }

  public Declarations(T value) {
    this.value = value;
  }

  protected Declarations() {
    this(null);
  }

  public <U> Declarations(U first, T second) throws IllegalArgumentException, IllegalStateException {
    super();
    this.value = second;
  }

  public abstract int size();

  public final synchronized strictfp double compute(final int a, long... rest) {
    return a;
  }

  native void nativeMethod();

  int legacyArray()[] {
    return new int[0];
  }

  public static <K, V extends Number & Comparable<V>> Map<K, List<V>> group(Collection<? extends V> items, Function<? super V, K> key) {
    return null;
  }

  @Override
  public int compareTo(Declarations<T> other) {
    return 0;
  }

  void receiver(Declarations<T> this, int a) {
  }

  class Inner {
    Inner() {
      Declarations.this.counter++;
    }
  }

  static class Nested<E> extends Inner implements Runnable {
    Nested(Declarations<?> outer) {
      outer.super();
    }

    public void run() {
    }
  }

  interface Shape {
    int SIDES = 0;

    double area();

    default String describe() {
      return "shape " + area();
    }

    static Shape unit() {
      return () -> 1.0;
    }

    private int helper() {
      return SIDES;
    }
  }

  enum Planet implements Shape {
    MERCURY(3.303e+23, 2.4397e6) {
      @Override
      public String describe() {
        return "closest";
      }
    },
    EARTH(5.976e+24, 6.37814e6),
    ;

    private final double mass, radius;

    Planet(double mass, double radius) {
      this.mass = mass;
      this.radius = radius;
    }

    public double area() {
      return 4 * Math.PI * radius * radius;
    }
  }

  enum Empty { }

  enum Trailing { A, B, }

  record Point(int x, int y) implements Shape {
    static int ORIGINS = 0;

    Point {
      if (x < 0) throw new IllegalArgumentException();
    }

    Point(int both) {
      this(both, both);
    }

    public double area() {
      return 0;
    }
  }

  record Box<E>(E content, @Deprecated List<E>... more) { }

  @interface Marker { }

  @java.lang.annotation.Retention(java.lang.annotation.RetentionPolicy.RUNTIME)
  @interface Info {
    String name() default "none";
    int[] values() default {1, 2};
    Class<?> kind() default Object.class;
    Marker marker() default @Marker;
    int LIMIT = 10;
  }

  @Info(name = "x", values = {3}, kind = int.class)
  @Marker
  @Deprecated(since = "9", forRemoval = true)
  void annotated(@Marker int a) {
  }
}

final class Second {
}

interface Third<A, B> extends Comparable<A>, Iterable<B> {
}

;
