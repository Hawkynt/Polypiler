/* The gcc twins of the overlay scenarios of #375 (tests/features/ir/ir-overlay.feature). Every pun goes
   through memcpy, the defined way in ISO C, or through a union, which C11 6.5.2.3 footnote 95 defines as
   the stored bytes reinterpreted. The big-endian unions use gcc's scalar_storage_order attribute, so that
   the byte order of the union is the one stated whatever the host is. Each line is a name and a value;
   OverlayTwinTests computes the same lines with the interpreter and compares them with gcc.expected. */
#include <stdint.h>
#include <stdio.h>
#include <string.h>

typedef union { uint32_t word; uint8_t bytes[4]; } __attribute__((scalar_storage_order("little-endian"))) WordLittle;
typedef union { uint32_t word; uint8_t bytes[4]; } __attribute__((scalar_storage_order("big-endian"))) WordBig;
typedef union { uint8_t b; uint32_t w; uint64_t q; } __attribute__((scalar_storage_order("little-endian"))) WideLittle;
typedef union { uint8_t b; uint32_t w; uint64_t q; } __attribute__((scalar_storage_order("big-endian"))) WideBig;
typedef union { uint8_t b[5]; uint32_t w; } Rounded;

static uint32_t f32_bits(float value) { uint32_t bits; memcpy(&bits, &value, sizeof bits); return bits; }
static float bits_f32(uint32_t bits) { float value; memcpy(&value, &bits, sizeof value); return value; }
static uint64_t f64_bits(double value) { uint64_t bits; memcpy(&bits, &value, sizeof bits); return bits; }
static double bits_f64(uint64_t bits) { double value; memcpy(&value, &bits, sizeof value); return value; }

static void bytes(const char *name, const uint8_t *data, size_t count) {
  printf("%s", name);
  for (size_t index = 0; index < count; ++index)
    printf(" %02X", data[index]);
  printf("\n");
}

int main(void) {
  printf("bitcast-f32-1.0 %08X\n", f32_bits(1.0f));
  printf("bitcast-u32-C0000000 %.1f\n", bits_f32(0xC0000000u));
  printf("bitcast-f64-minus-zero %016llX\n", (unsigned long long)f64_bits(-0.0));
  printf("nan-7FA00001 %08X\n", f32_bits(bits_f32(0x7FA00001u)));
  printf("nan-FF800001 %08X\n", f32_bits(bits_f32(0xFF800001u)));
  printf("nan-7FF4000000000001 %016llX\n", (unsigned long long)f64_bits(bits_f64(0x7FF4000000000001ull)));

  WordLittle little = { .word = 0x11223344u };
  WordBig big = { .word = 0x11223344u };
  bytes("word-little", little.bytes, 4);
  bytes("word-big", big.bytes, 4);

  WideLittle wideLittle = { .q = 0x1122334455667788ull };
  WideBig wideBig = { .q = 0x1122334455667788ull };
  printf("wide-size %zu\n", sizeof(WideLittle));
  printf("wide-little %08X %02X\n", wideLittle.w, wideLittle.b);
  printf("wide-big %08X %02X\n", wideBig.w, wideBig.b);
  printf("rounded-size %zu\n", sizeof(Rounded));
  return 0;
}
