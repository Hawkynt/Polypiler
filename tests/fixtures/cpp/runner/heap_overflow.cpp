// Reads past the end of a heap buffer for i = 4.
#include <vector>

int peek(int i) {
  std::vector<int> v{10, 20, 30, 40};
  return v[static_cast<std::size_t>(i)];
}
