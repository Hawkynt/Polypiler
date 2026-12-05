// Leaves the process while it loads, outside any call.
declare const process: { exit(code: number): never };
process.exit(3);

export function f(): number {
  return 1;
}
