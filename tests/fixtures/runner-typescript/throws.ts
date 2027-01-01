// One function per row of the trap table, and values that are no Error.
export function fail(kind: number): number {
  switch (kind) {
    case 0: throw new Error('plain');
    case 1: throw new TypeError('typed');
    case 2: return new DataView(new ArrayBuffer(2)).getUint32(0);
    case 3: return new Uint8Array(kind - 4).length;
    case 4: return Number(1n / BigInt(kind - 4));
    case 5: throw 'text';
    case 6: new Uint8Array(2).set([1, 2, 3], 1); return 0;
    default: return kind;
  }
}

export class Custom extends Error {}

export function custom(): number {
  throw new Custom('own');
}
