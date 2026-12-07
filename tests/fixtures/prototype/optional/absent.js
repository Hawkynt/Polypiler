// A variable that both absent values reach and that the program tells apart: an optional of both
// missing values keeps those apart (#2029). Written for this repository.

export function f(x) { return x === undefined ? 1 : x === null ? 2 : x; }
