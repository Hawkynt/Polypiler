/* The second opinion on binary128 of #384: GCC's __float128 (libgcc's soft-fp, libquadmath for
 * sqrtq, fmaq, remainderq and llrintq), run by Polypiler.Tests.Acceptance/Types/QuadGccOracleTests.cs.
 *
 * Reads lines "<operation> <mode> <a> <b> <c>": the mode rne, rtz, rup or rdn, the operands as hex bits
 * (unused ones 0). Writes for each line "<result bits in hex> <flags>", the flags in TestFloat's bits:
 * 1 inexact, 2 underflow, 4 overflow, 8 division by zero, 16 invalid.
 *
 *   gcc -O1 -frounding-math -o quad quad.c -lquadmath -lm */
#include <fenv.h>
#include <quadmath.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#pragma STDC FENV_ACCESS ON

typedef unsigned __int128 u128;

static u128 hex(const char *text) {
  u128 value = 0;
  for (; *text; ++text)
    value = value << 4 | (u128)(*text <= '9' ? *text - '0' : (*text | 0x20) - 'a' + 10);
  return value;
}

static __float128 q(u128 bits) { __float128 value; memcpy(&value, &bits, 16); return value; }
static u128 qb(__float128 value) { u128 bits; memcpy(&bits, &value, 16); return bits; }
static double d(u128 bits) { uint64_t low = (uint64_t)bits; double value; memcpy(&value, &low, 8); return value; }
static u128 db(double value) { uint64_t bits; memcpy(&bits, &value, 8); return bits; }
static float f(u128 bits) { uint32_t low = (uint32_t)bits; float value; memcpy(&value, &low, 4); return value; }
static u128 fb(float value) { uint32_t bits; memcpy(&bits, &value, 4); return bits; }
static _Float16 h(u128 bits) { uint16_t low = (uint16_t)bits; _Float16 value; memcpy(&value, &low, 2); return value; }
static u128 hb(_Float16 value) { uint16_t bits; memcpy(&bits, &value, 2); return bits; }

int main(void) {
  char op[32], mode[8], a[40], b[40], c[40];
  while (scanf("%31s %7s %39s %39s %39s", op, mode, a, b, c) == 5) {
    u128 x = hex(a), y = hex(b), z = hex(c), out = 0;
    fesetround(!strcmp(mode, "rtz") ? FE_TOWARDZERO : !strcmp(mode, "rup") ? FE_UPWARD : !strcmp(mode, "rdn") ? FE_DOWNWARD : FE_TONEAREST);
    feclearexcept(FE_ALL_EXCEPT);
    if (!strcmp(op, "add")) out = qb(q(x) + q(y));
    else if (!strcmp(op, "sub")) out = qb(q(x) - q(y));
    else if (!strcmp(op, "mul")) out = qb(q(x) * q(y));
    else if (!strcmp(op, "div")) out = qb(q(x) / q(y));
    else if (!strcmp(op, "rem")) out = qb(remainderq(q(x), q(y)));
    else if (!strcmp(op, "sqrt")) out = qb(sqrtq(q(x)));
    else if (!strcmp(op, "fma")) out = qb(fmaq(q(x), q(y), q(z)));
    else if (!strcmp(op, "f128_to_f64")) out = db((double)q(x));
    else if (!strcmp(op, "f128_to_f32")) out = fb((float)q(x));
    else if (!strcmp(op, "f128_to_f16")) out = hb((_Float16)q(x));
    else if (!strcmp(op, "f64_to_f128")) out = qb((__float128)d(x));
    else if (!strcmp(op, "f32_to_f128")) out = qb((__float128)f(x));
    else if (!strcmp(op, "f16_to_f128")) out = qb((__float128)h(x));
    else if (!strcmp(op, "i64_to_f128")) out = qb((__float128)(int64_t)(uint64_t)x);
    else if (!strcmp(op, "u64_to_f128")) out = qb((__float128)(uint64_t)x);
    else if (!strcmp(op, "f128_to_i64")) out = (uint64_t)llrintq(q(x));
    else { fprintf(stderr, "unknown operation %s\n", op); return 2; }
    int raised = fetestexcept(FE_ALL_EXCEPT);
    fesetround(FE_TONEAREST);
    int flags = (raised & FE_INEXACT ? 1 : 0) | (raised & FE_UNDERFLOW ? 2 : 0) | (raised & FE_OVERFLOW ? 4 : 0)
      | (raised & FE_DIVBYZERO ? 8 : 0) | (raised & FE_INVALID ? 16 : 0);
    printf("%016llx%016llx %02x\n", (unsigned long long)(out >> 64), (unsigned long long)out, flags);
  }
  return 0;
}
