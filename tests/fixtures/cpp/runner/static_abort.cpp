// Aborts while the program starts, before the driver reads its first line.
#include <cstdlib>

static const int boom = (std::abort(), 0);

int never(int x) { return x + boom; }
