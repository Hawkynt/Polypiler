
uint32_t adler32(std::span<const uint8_t> data) {
  uint32_t a = 1u;
  uint32_t b = 0u;
  for (std::size_t i = 0; i < data.size(); ++i) {
    a = (a + static_cast<uint32_t>(data[i])) % 65521u;
    b = (b + a) % 65521u;
  }
  return (b << 16) | a;
}
