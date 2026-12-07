// The two node modules the tests use, declared here because the sandbox installs no @types/node.
declare module 'node:test' {
  export default function test(name: string, body: () => void): void;
}

declare module 'node:assert/strict' {
  const assert: { equal(actual: unknown, expected: unknown): void };
  export default assert;
}
