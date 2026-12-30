// The f64 transport: a number travels as its eight bytes.
export function add(a: number, b: number): number {
  return a + b;
}

// The identity: a number comes back with every bit it went in with.
export function echo(x: number): number {
  return x;
}
