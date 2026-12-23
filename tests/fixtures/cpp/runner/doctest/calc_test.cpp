// A generated package's tests: two pass, one fails on purpose.
#include <doctest.h>

static int add(int a, int b) { return a + b; }

TEST_CASE("add adds") { CHECK(add(2, 3) == 5); }

TEST_CASE("add is commutative") { CHECK(add(1, 7) == add(7, 1)); }

TEST_CASE("one is two") { CHECK(1 == 2); }
