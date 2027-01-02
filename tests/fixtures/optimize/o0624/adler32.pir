# Readable tree sketch (ADR 0009), constructed by DelayedModularReductionSteps.
export F(data: u8[]) -> u32 {
  a: u32 = 1; b: u32 = 0;
  for (i: i32 = 0; i < length(data); i = i + 1) {
    a = (a + u32(data[i])) % 65521;
    b = (b + a) % 65521;
  }
  return b << 16 | a;
}
# After: blocks of at most 5552 passes that only add, and a = a % 65521; b = b % 65521; behind each.
