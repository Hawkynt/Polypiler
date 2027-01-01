// Never returns: the loop reads a volatile, so the compiler may not remove it.
#include <cstdint>

volatile bool forever = true;

namespace conformance {

std::uint32_t add(std::uint32_t a, std::uint32_t b) {
  while (forever) {
  }
  return a + b;
}

}
