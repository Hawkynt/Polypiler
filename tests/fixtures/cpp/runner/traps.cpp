// One function per row of the trap tables: exceptions the driver catches, and deaths it cannot.
#include <climits>
#include <csignal>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <exception>
#include <stdexcept>

struct past_end : std::out_of_range {
  past_end() : std::out_of_range("past the end") {}
};

int throw_out_of_range(int) { throw std::out_of_range("index"); }
int throw_invalid_argument(int) { throw std::invalid_argument("argument"); }
int throw_domain_error(int) { throw std::domain_error("domain"); }
int throw_overflow_error(int) { throw std::overflow_error("overflow"); }
int throw_runtime_error(int) { throw std::runtime_error("runtime"); }
int throw_int(int x) { throw x; }
int throw_derived(int) { throw past_end(); }

int ply_trap_one(int) {
  std::fputs("ply_trap 1\n", stderr);
  std::fflush(stderr);
  std::_Exit(70);
}

int add_overflow(int x) { return INT_MAX + x; }
int divide(int x) { return 1 / x; }
int shift(int x) { return 1 << x; }
int index(int x) {
  int a[4] = {1, 2, 3, 4};
  return a[x];
}
int deref(int x) {
  int* p = x == 0 ? nullptr : &x;
  return *p;
}
#pragma GCC diagnostic ignored "-Wreturn-type"
int no_return(int x) {
  if (x > 0)
    return 1;
}
int narrow(double x) { return static_cast<int>(x); }
int terminate_noexcept(int x) noexcept {
  if (x == 0)
    throw std::runtime_error("from noexcept");
  return x;
}
int raise_term(int) {
  std::raise(SIGTERM);
  return 0;
}
