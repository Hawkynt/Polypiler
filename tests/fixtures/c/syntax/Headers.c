/* The standard headers: their typedef names are types, their keyword macros keywords. */
#include <stdio.h>
#include <stdint.h>
#include <stddef.h>
#include <stdbool.h>
#include <stdarg.h>
#include <stdlib.h>
#include <string.h>
#include <assert.h>
#pragma pack(push, 1)
struct Packed { char c; int i; };
#pragma pack(pop)
uint32_t checksum(const uint8_t *data, size_t length) {
  uint32_t sum = 0;
  for (size_t i = 0; i < length; i++)
    sum += data[i];
  return sum;
}
static bool ready = true;
int sum_all(int count, ...) {
  va_list args;
  va_start(args, count);
  int total = 0;
  for (int i = 0; i < count; i++)
    total += va_arg(args, int);
  va_end(args);
  return total;
}
size_t where = offsetof(struct Packed, i);
static_assert(sizeof(uint16_t) == 2, "two bytes");
int print(FILE *out) {
  ptrdiff_t gap = 0;
  int64_t big = INT64_MAX;
  char *copy = malloc(4);
  if (copy == NULL || !ready)
    return EOF;
  memset(copy, 0, 4);
  free(copy);
  return fprintf(out, "%d %lld\n", (int)gap, (long long)big);
}
