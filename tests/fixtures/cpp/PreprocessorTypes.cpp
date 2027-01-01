#include <cstdint>
#include <cstddef>
#include \
  <cmath>
// single-line comment
/* multi-line
   comment */
using namespace std;
using u32 = std::uint32_t;

int32_t literals_test() {
  int dec = 1'000;
  int hex = 0x1A;
  int bin = 0b1010;
  int oct = 012;
  uint32_t u = 10u;
  int64_t l = 20ll;
  uint64_t ul = 30ull;
  uint64_t bigHex = 0x1'0000'0000;
  uint32_t highHex = 0x80000000;
  int64_t bigDec = 3000000000;
  uint64_t hugeDec = 10000000000000000000ULL;
  char c1 = 'A';
  char c2 = '\n';
  char c3 = '\r';
  char c4 = '\t';
  char c5 = '\\';
  char c6 = '\'';
  char c7 = '\"';
  char c8 = '\0';
  char c9 = '\x42';
  return dec + hex + bin + oct + (int)u + (int)l + (int)ul
    + (bigHex > 0 ? 1 : 0) + (highHex > 0u ? 1 : 0) + (bigDec > 0 ? 1 : 0) + (hugeDec > 0ull ? 1 : 0)
    + (int)c1 + (int)c2 + (int)c3 + (int)c4 + (int)c5 + (int)c6 + (int)c7 + (int)c8 + (int)c9;
}

double all_types(
  bool b, char c, signed char sc, unsigned char uc,
  short s, unsigned short us, int i, unsigned int ui,
  long l, unsigned long ul, long long ll, unsigned long long ull,
  float f, double d, std::size_t sz, std::int8_t i8, std::uint8_t u8,
  std::int16_t i16, std::uint16_t u16, std::int32_t i32, u32 uu32,
  std::int64_t i64, std::uint64_t u64) {
  double sum = 0.0;
  if (b) sum += 1.0;
  sum += (double)c + (double)sc + (double)uc + (double)s + (double)us;
  sum += (double)i + (double)ui + (double)l + (double)ul + (double)ll + (double)ull;
  sum += (double)f + d + (double)sz + (double)i8 + (double)u8;
  sum += (double)i16 + (double)u16 + (double)i32 + (double)uu32 + (double)i64 + (double)u64;
  return sum;
}

uint64_t sizes_sum() {
  return sizeof(bool) + sizeof(int8_t) + sizeof(int16_t) + sizeof(int32_t)
    + sizeof(int64_t) + sizeof(float) + sizeof(double) + sizeof(std::string);
}
