// Identity functions, one per scalar and sequence type the runner transports.
#include <array>
#include <cstdint>
#include <span>
#include <string>
#include <string_view>
#include <vector>

bool id_bool(bool v) { return v; }
char id_char(char v) { return v; }
signed char id_schar(signed char v) { return v; }
unsigned char id_uchar(unsigned char v) { return v; }
short id_short(short v) { return v; }
unsigned short id_ushort(unsigned short v) { return v; }
int id_int(int v) { return v; }
unsigned id_uint(unsigned v) { return v; }
long long id_llong(long long v) { return v; }
unsigned long long id_ullong(unsigned long long v) { return v; }
std::int8_t id_i8(std::int8_t v) { return v; }
std::uint16_t id_u16(std::uint16_t v) { return v; }
std::int64_t id_i64(std::int64_t v) { return v; }
char8_t id_char8(char8_t v) { return v; }
char16_t id_char16(char16_t v) { return v; }
char32_t id_char32(char32_t v) { return v; }
float id_float(float v) { return v; }
double id_double(double v) { return v; }
std::vector<std::uint8_t> id_vector(const std::vector<std::uint8_t>& v) { return v; }
std::array<int, 4> id_array(std::array<int, 4> v) { return v; }
std::uint32_t sum_span(std::span<const std::uint8_t> v) {
  std::uint32_t sum = 0;
  for (auto b : v) sum += b;
  return sum;
}
std::string id_view(std::string_view v) { return std::string(v); }
std::string id_string(const std::string& v) { return v; }
