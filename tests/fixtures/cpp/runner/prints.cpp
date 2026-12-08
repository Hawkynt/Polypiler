// Writes to standard output, which belongs to the driver protocol.
#include <cstdio>

int chatty(int x) {
  std::puts("hello");
  return x;
}
