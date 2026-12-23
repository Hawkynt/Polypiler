// A unit with a program of its own: Execute runs it, the driver still calls the export.
#include <cstdio>

int square(int x) { return x * x; }

int main(int argc, char**) {
  std::printf("arguments: %d\n", argc - 1);
  return 3;
}
