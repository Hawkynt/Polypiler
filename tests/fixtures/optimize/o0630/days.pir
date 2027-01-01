# Readable tree sketch (ADR 0009), constructed by ValueTableSteps.
export F(m: i32) -> i32 {
  switch (m) {
    case 1, 3, 5, 7, 8, 10, 12: return 31;
    case 2: return 28;
    case 4, 6, 9, 11: return 30;
    default: return 0;
  }
}
# After: table FValues: u8[12]; index: u32 = (u32)m - 1; return index < 12 ? (i32)FValues[index] : 0;
