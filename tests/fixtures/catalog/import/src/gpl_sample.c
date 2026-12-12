/* SPDX-License-Identifier: GPL-3.0-only */
/* A hand-written sample of the catalog import fixtures (#600): an 8-bit sum. */
#include <stddef.h>
#include <stdint.h>

uint8_t sum8(const uint8_t *bytes, size_t length) {
  uint8_t sum = 0;
  for (size_t index = 0; index < length; ++index)
    sum = (uint8_t)(sum + bytes[index]);
  return sum;
}
