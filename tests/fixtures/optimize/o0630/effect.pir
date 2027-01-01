# Readable tree sketch (ADR 0009), constructed by ValueTableSteps.
global logged: i32 = 0
private Log() -> void { logged = logged + 1; }
export F(m: i32) -> i32 {
  switch (m) {
    case 1, 3, 5, 7, 8, 10, 12: return 31;
    case 2: Log(); return 28;
    case 4, 6, 9, 11: return 30;
    default: return 0;
  }
}
# After: unchanged, as the section of 2 has an effect.
