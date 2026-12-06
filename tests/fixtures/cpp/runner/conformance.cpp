// The add and div of the runner conformance suite, in a namespace: the global div is the C library's.
#include <cstdint>
#include <stdexcept>

namespace conformance {

std::uint32_t add(std::uint32_t a, std::uint32_t b) { return a + b; }

std::int32_t div(std::int32_t a, std::int32_t b) {
  if (b == 0)
    throw std::domain_error("division by zero");
  return a / b;
}

}
