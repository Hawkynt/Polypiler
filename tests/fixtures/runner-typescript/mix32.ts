// A u32 on a number: the supplied signature names the width the declaration cannot.
export function mix(x: number, k: number): number {
  return Math.imul(x ^ k, 0x9E3779B1) >>> 0;
}
