// Rotates left; deliberately undefined for n = 0, where the right shift is by 32.
#include <cstdint>

std::uint32_t rotl32(std::uint32_t x, std::uint8_t n) { return (x << n) | (x >> (32 - n)); }
