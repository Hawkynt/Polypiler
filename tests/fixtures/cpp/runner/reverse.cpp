// Parameters the call changes: a span reversed in place, a reference bumped, a reference written.
#include <algorithm>
#include <array>
#include <cstdint>
#include <span>

void reverse(std::span<std::uint8_t> data) { std::reverse(data.begin(), data.end()); }

void bump(int& x) { ++x; }

void answer(int& x) { x = 42; }

int sum4(const std::array<int, 4>& values) { return values[0] + values[1] + values[2] + values[3]; }
