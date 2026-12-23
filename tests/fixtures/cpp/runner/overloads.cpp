// Declarations the runner cannot transport: an overload set and a raw pointer.
int twice(int x) { return 2 * x; }
long twice(long x) { return 2 * x; }

int first(const int* values) { return values[0]; }

namespace kernels {
int triple(int x) { return 3 * x; }
}
