// Patterns (Java 21): type and record patterns in switch and instanceof, guards, case null.
class Patterns {
  sealed interface Shape permits Circle, Square, Rect { }
  record Circle(double r) implements Shape { }
  record Square(double side) implements Shape { }
  record Rect(Point a, Point b) implements Shape { }
  record Point(int x, int y) { }

  static double area(Shape shape) {
    return switch (shape) {
      case Circle c when c.r() > 10 -> -1;
      case Circle c -> Math.PI * c.r() * c.r();
      case Square(double side) -> side * side;
      case Rect(Point(var x1, var y1), Point(int x2, int y2)) -> Math.abs((x2 - x1) * (y2 - y1));
    };
  }

  static String describe(Object o) {
    if (o instanceof Point(int x, int y) && x == y) return "diagonal";
    switch (o) {
      case null -> { return "null"; }
      case String s when s.isEmpty() -> { return "empty"; }
      case Integer i -> { return "int " + i; }
      default -> { return "other"; }
    }
  }

  static int fallback(Object o) {
    return switch (o) {
      case null, default -> 0;
    };
  }
}
