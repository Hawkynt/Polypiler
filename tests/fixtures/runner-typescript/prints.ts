// Writes to standard output inside the call, which the protocol owns.
export function noisy(x: number): number {
  console.log('stray');
  return x;
}
