# Readable tree sketch (ADR 0009), constructed by LoopNestFlatteningSteps.
export F(p: i32[], h: i32, w: i32) -> void {
  for (y: i32 = 0; y < h; y = y + 1)
    for (x: i32 = 0; x < w; x = x + 1)
      p[y * w + x] = 0;
}
# Unchanged: h * w may overflow.
