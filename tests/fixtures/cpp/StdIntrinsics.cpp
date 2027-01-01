#include <cmath>
#include <cstdint>
#include <algorithm>
#include <array>
#include <string>

constexpr int kBase = 10;
constexpr double kScale = 2.0;
constexpr bool kFlag = true;
static const std::string kTag = "ok";
constexpr std::array<uint32_t, 4> kTable = {1u, 2u, 3u, 4u};
static const std::string kWords[] = {"a", "b"};
static int gCounter = 5;

namespace {
  int hidden_helper(int x) { return x + kBase; }
}

namespace math {
  int add(int a, int b) { return a + b; }
}

namespace other {
  int add(int a, int b) { return a + b + 1; }
}

template<typename T>
T generic_add(T a, T b) {
  return a + b;
}

template<typename T>
T generic_first(std::span<const T> s) {
  return s[0];
}

int forward_declared(int x);

int forward_declared(int x) { return x * 2; }

double math_intrinsics(double d, float f) {
  double r = std::abs(-d) + std::fabs(-3) + std::sqrt(d) + std::floor(d) + std::ceil(d) + std::trunc(d) + std::round(d);
  r += std::copysign(d, -1.0) + (double)std::copysign(f, -1.0f);
  r += std::min(d, 10.0) + std::max<double>(d, 1.0) + std::clamp(d, 0.0, 5.0);
  r += std::clamp<int>(10, 0, 5);
  int flags = (std::isnan(d) ? 1 : 0) + (std::isinf(d) ? 2 : 0) + (std::isfinite(d) ? 4 : 0) + (std::isnormal(d) ? 8 : 0);
  return r + flags + (kFlag ? kScale : 0.0);
}

uint64_t bit_intrinsics(uint32_t x, float f, double d) {
  uint32_t r1 = std::rotl(x, 4);
  uint32_t r2 = std::rotr(r1, 4);
  int lz = std::countl_zero(x);
  int tz = std::countr_zero(x);
  int pc = std::popcount(x);
  uint32_t bs = std::byteswap(x);
  uint32_t fb = std::bit_cast<uint32_t>(f);
  float bf = std::bit_cast<float>(fb);
  int32_t fi = std::bit_cast<int32_t>(bf);
  float bf2 = std::bit_cast<float>(fi);
  uint64_t db = std::bit_cast<uint64_t>(d);
  double bd = std::bit_cast<double>(db);
  int64_t di = std::bit_cast<int64_t>(bd);
  double bd2 = std::bit_cast<double>(di);
  int32_t same = std::bit_cast<int32_t>(fi);
  uint32_t i2u = std::bit_cast<uint32_t>(same);
  uint32_t rc = reinterpret_cast<uint32_t>(bf2);
  return (uint64_t)r2 + (uint64_t)lz + (uint64_t)tz + (uint64_t)pc + (uint64_t)bs
    + (uint64_t)i2u + (uint64_t)rc + (bd2 > 0.0 ? 1ull : 0ull);
}

int run_all(std::span<const int> sp) {
  gCounter += 1;
  int a = generic_add(3, 4);
  double b = generic_add<double>(1.5, 2.5);
  int c = generic_first(sp);
  int d = math::add(1, 2) + other::add(1, 2) + hidden_helper(0) + forward_declared(2);
  return a + (int)b + c + d + gCounter + (int)kTable[2] + (kTag == "ok" && kWords[0] == "a" ? 1 : 0);
}
