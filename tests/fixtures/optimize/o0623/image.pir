# Readable tree sketch (ADR 0009), constructed by LoopNestFlatteningSteps.
export F(p: i32[]) -> void {
  for (y: i32 = 0; y < 480; y = y + 1)
    for (x: i32 = 0; x < 640; x = x + 1)
      p[y * 640 + x] = 0;
}
# After: for (index: i32 = 0; index < 307200; index = index + 1) p[index] = 0;
