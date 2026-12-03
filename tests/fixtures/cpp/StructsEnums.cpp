
enum class Color : uint8_t {
  Red = 0,
  Green = 1,
  Blue = 1 << 2
};

enum Flags {
  None = 0,
  A = 1,
  B = 2,
  AB = A | B
};

struct Point {
  int x = 0;
  int y = 0;
  bool operator==(const Point&) const = default;
};

int struct_ops(Point p) {
  Point q{1, 2};
  Point r(3, 4);
  Point z{};
  Point partial{7};
  q.x += 5;
  int eq = (p == q) ? 1 : 0;
  int neq = (p != r) ? 1 : 0;
  return q.x + q.y + r.x + r.y + z.x + partial.x + partial.y + eq + neq + (int)sizeof(Point);
}

int enum_ops(Color c) {
  int code = static_cast<int>(c);
  Color back = static_cast<Color>(code);
  int extra = (c == back && c != Color::Blue) ? 10 : 0;
  switch (c) {
    case Color::Red: return code + extra + 1 + static_cast<int>(AB);
    case Color::Green: return code + extra + 2;
    default: return code + extra + 3;
  }
}
