# Readable tree sketch (ADR 0009), constructed by DelayedModularReductionSteps.
export F(data: u8[], o: u32[]) -> void {
  s: u32 = 0;
  for (i: i32 = 0; i < length(data); i = i + 1) {
    s = (s + u32(data[i])) % 65521;
    o[i] = s;
  }
}
# After: unchanged, each reduced value is stored.
