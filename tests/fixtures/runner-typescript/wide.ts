// The rows of the derivation table beyond number: bigint, typed arrays, arrays, optional values,
// tuples and object types, in and out.
export function same(x: bigint): bigint {
  return x;
}

export function scale(values: Float32Array, factor: number): Float32Array {
  return values.map((value) => value * factor);
}

export function reverse(bytes: Uint8Array): Uint8Array {
  return bytes.slice().reverse();
}

export function total(values?: number[]): number {
  return values === undefined ? -1 : values.reduce((sum, value) => sum + value, 0);
}

export function fill(values: number[]): void {
  for (let index = 0; index < values.length; ++index)
    values[index] = index * 2;
}

export function swap(pair: [number, boolean]): [boolean, number] {
  return [pair[1], pair[0]];
}

export interface Point {
  x: number;
  y: number;
}

export function manhattan(point: Point): number {
  return Math.abs(point.x) + Math.abs(point.y);
}

export function label(flag: boolean, name: string | null): string {
  return (flag ? '+' : '-') + (name ?? '?');
}

export function isArray(values: number[]): boolean {
  return Array.isArray(values);
}

export function first(values: BigUint64Array): bigint {
  return values[0];
}
