#include <array>
#include <cstdint>
#include <optional>
#include <span>
#include <string>
#include <vector>

namespace outer {
  namespace inner {
    inline int deep_fn(int const x) { return x + 1; }
  }
}

struct Pair {
  int a;
  int b;
};

int gBrace{7};
const int gDynConst = gBrace + 1;

void early_void(int x) {
  if (x < 0) return;
}

int struct_span_and_ptr(std::span<Pair> ps, const Pair* pp, const std::string* sp) {
  return ps[0].a + pp[0].b + (int)sp[0].size();
}

double branches_test(int x, std::span<int> rw) {
  early_void(x);
  const auto y = x;
  const int z = 3;
  int dup = 1;
  {
    int dup = 2;
    rw[0] = dup;
  }
  double sci = 1.5e+2 + 2.5e-1 + 3.0L;
  uint64_t big = 10000000000000000000;
  std::array<int, 3> arr = {1, 2, 3, };
  int arrowVal = Pair{4, 5}->a;
  bool cmp = (x <= 10) && (x >= 0) && (x > -1) && (x < 20);
  double tern1 = cmp ? 1 : 2.5;
  auto tern2 = cmp ? std::optional<int>{1} : 2;
  auto tern3 = cmp ? 2 : std::optional<int>{1};
  double mathInt = std::sqrt(9) + (std::isnan(0) ? 1.0 : 0.0) + std::min<int>(1, 2) + std::max(1, 2);
  auto d1 = rw.data();
  auto d2 = arr.data();
  int gRead = ::gBrace + gDynConst + outer::inner::deep_fn(y + z + dup);
  std::vector<std::array<int, 2>> nestedAngle;
  return sci + (big > 0ull ? 1.0 : 0.0) + arrowVal + tern1 + tern2.value() + tern3.value()
    + mathInt + d1[0] + d2[0] + gRead + (int)nestedAngle.size();
}
