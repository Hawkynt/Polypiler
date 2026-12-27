/* The x87 cross-check of #131: 10 000 random f80 operations per operator and rounding mode, computed by
   the FPU through gcc's long double with fesetround, from SplitMix64 streams of the seed 206.
   Usage: x87 <operator> <mode>; writes one result per line in hex (20 digits for f80, 16 for f64, 8
   for f32). Operators: add sub mul div sqrt rem to-f64 to-f32; modes: rne rtz rup rdn.
   The operands are drawn as Polypiler.Tests/Types/Extended80Tests.cs draws them. */
#include <fenv.h>
#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#pragma STDC FENV_ACCESS ON

static uint64_t state;

static uint64_t next(void) {
  uint64_t z = (state += 0x9E3779B97F4A7C15ULL);
  z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ULL;
  z = (z ^ (z >> 27)) * 0x94D049BB133111EBULL;
  return z ^ (z >> 31);
}

/* A canonical f80: one in eight anywhere in the exponent range (denormals included), the others within
   2^±64 of 1. */
static long double draw(void) {
  uint64_t significand = next() | 0x8000000000000000ULL;
  uint64_t r = next();
  unsigned exponent;
  if ((r & 7) == 0) {
    exponent = (unsigned)((r >> 3) % 0x7FFF);
    if (exponent == 0)
      significand &= 0x7FFFFFFFFFFFFFFFULL;
  } else {
    exponent = 16383 - 64 + (unsigned)((r >> 3) % 129);
  }
  uint16_t top = (uint16_t)(exponent | ((r >> 62) & 1) << 15);
  long double value = 0;
  memcpy(&value, &significand, 8);
  memcpy((char *)&value + 8, &top, 2);
  return value;
}

static void print80(long double value) {
  uint64_t significand;
  uint16_t top;
  memcpy(&significand, &value, 8);
  memcpy(&top, (char *)&value + 8, 2);
  printf("%04X%016llX\n", top, (unsigned long long)significand);
}

int main(int argc, char **argv) {
  static const char *operators[] = {"add", "sub", "mul", "div", "sqrt", "rem", "to-f64", "to-f32"};
  static const char *modes[] = {"rne", "rtz", "rup", "rdn"};
  static const int roundings[] = {FE_TONEAREST, FE_TOWARDZERO, FE_UPWARD, FE_DOWNWARD};
  int op = -1, mode = -1;
  for (int i = 0; i < 8; ++i) if (argc > 1 && strcmp(argv[1], operators[i]) == 0) op = i;
  for (int i = 0; i < 4; ++i) if (argc > 2 && strcmp(argv[2], modes[i]) == 0) mode = i;
  if (op < 0 || mode < 0)
    return 2;
  state = 206ULL * 64 + (uint64_t)op * 8 + (uint64_t)mode;
  fesetround(roundings[mode]);
  for (int i = 0; i < 10000; ++i) {
    volatile long double a = draw();
    volatile long double b = op <= 3 || op == 5 ? draw() : 0;
    switch (op) {
      case 0: print80(a + b); break;
      case 1: print80(a - b); break;
      case 2: print80(a * b); break;
      case 3: print80(a / b); break;
      case 4: print80(sqrtl(a)); break;
      case 5: print80(fmodl(a, b)); break;
      case 6: { volatile double d = (double)a; uint64_t u; memcpy(&u, (const void *)&d, 8); printf("%016llX\n", (unsigned long long)u); break; }
      default: { volatile float f = (float)a; uint32_t u; memcpy(&u, (const void *)&f, 4); printf("%08X\n", u); break; }
    }
  }
  return 0;
}
