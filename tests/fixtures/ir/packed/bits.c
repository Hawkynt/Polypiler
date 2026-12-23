/* The gcc twin of the packed bit fields of #377 (tests/features/ir/ir-packed.feature): C bit fields laid out by
   gcc for x86-64, the System V AMD64 ABI's rule. For each struct it prints its size, then for each field the
   bytes of the struct when only that field holds all ones; then the values signed fields read from a unit.
   PackedFieldTests lays the same fields out with IrPackedFields.LayOutC, stores the same values through the
   interpreter and compares its lines with gcc.expected. */
#include <stdint.h>
#include <stdio.h>
#include <string.h>

typedef struct { uint8_t a : 3, b : 5, c : 4, d : 6, e : 1; } S8;
typedef struct { uint16_t a : 5, b : 11, c : 7, : 0, d : 9; } S16;
typedef struct { uint32_t a : 1, b : 31, c : 17, d : 16; } S32;
typedef struct { uint64_t a : 40, b : 30, c : 24; } S64;
typedef struct { int8_t lo : 4, hi : 4; } Signed8;

static void bytes(const char *name, const void *data, size_t count) {
  const uint8_t *octets = data;
  printf("%s", name);
  for (size_t index = 0; index < count; ++index)
    printf(" %02X", octets[index]);
  printf("\n");
}

#define FIELD(T, f) do { T s; memset(&s, 0, sizeof s); s.f = -1; bytes(#T "." #f, &s, sizeof s); } while (0)

int main(void) {
  printf("S8 %zu\n", sizeof(S8));
  FIELD(S8, a); FIELD(S8, b); FIELD(S8, c); FIELD(S8, d); FIELD(S8, e);
  printf("S16 %zu\n", sizeof(S16));
  FIELD(S16, a); FIELD(S16, b); FIELD(S16, c); FIELD(S16, d);
  printf("S32 %zu\n", sizeof(S32));
  FIELD(S32, a); FIELD(S32, b); FIELD(S32, c); FIELD(S32, d);
  printf("S64 %zu\n", sizeof(S64));
  FIELD(S64, a); FIELD(S64, b); FIELD(S64, c);

  const int8_t stored[] = { 7, 8, -8, -9 };
  for (size_t index = 0; index < sizeof stored; ++index) {
    Signed8 s;
    memset(&s, 0, sizeof s);
    s.hi = stored[index];
    uint8_t unit;
    memcpy(&unit, &s, 1);
    printf("Signed8.hi %d %02X %d\n", stored[index], unit, s.hi);
  }

  uint8_t unit = 0xF0;
  Signed8 s;
  memcpy(&s, &unit, 1);
  printf("Signed8 F0 %d %d\n", s.lo, s.hi);
  return 0;
}
