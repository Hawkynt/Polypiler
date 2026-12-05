// Does not compile: std::string is used without <string>, and a statement lacks its semicolon.
#include <cstdint>

namespace conformance {

std::uint32_t add(std::uint32_t a, std::uint32_t b) {
  std::string name = "add";
  return a + b
}

}
