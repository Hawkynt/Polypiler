// Bounds-checked access: std::vector::at throws std::out_of_range past the end.
#include <cstdint>
#include <vector>

int at(const std::vector<int>& v, std::uint64_t i) { return v.at(static_cast<std::size_t>(i)); }
