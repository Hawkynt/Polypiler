@EndToEnd @Layer.go
Feature: Go backend: integers of any size that are words
  JavaScript has no integer of 64 bits: its hashes compute with BigInt under a mask of 64 bits. Go has one, and the
  translation holds such words in it, across the functions, the loops and the arrays of a module (#3924), for as many
  bits as are read (#3944), as long as a variable is one (#3945), and with the bytes a loop counts (#3946). The methods of a class have a copy
  on words (#3979), public functions call theirs (#3980), and a method that is one operator is no call (#3982).

  Scenario Outline: The round of a hash is computed on words
    Given the JavaScript source "/** @param {bigint} value @param {int32} positions @returns {bigint} */ function RotR64n(value, positions) { const mask = 0xFFFFFFFFFFFFFFFFn; value = value & mask; positions = positions & 63; if (positions === 0) return value; return ((value >> BigInt(positions)) | (value << BigInt(64 - positions))) & mask; } /** @param {bigint} a @param {bigint} b @returns {bigint} */ function AndN(a, b) { return a & b; } /** @param {int32} n */ export function f(n) { let a = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n; for (let i = 0; i < 8; ++i) { a = AndN(a + RotR64n(a, 14), 0xFFFFFFFFFFFFFFFFn); } return Number(AndN(a, 0xFFFFFFFFn)) | 0; }"
    When it is translated to Go for "<profile>"
    Then the package does not contain "big.Int"
    And the package contains "bits.RotateLeft64("
    And "f" of 1 is -229734935 and of -1 is -883159077

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: Words gathered byte by byte fill an array that functions share
    Given the JavaScript source "/** @param {bigint} value @param {int32} positions @returns {bigint} */ function RotR64n(value, positions) { const mask = 0xFFFFFFFFFFFFFFFFn; value = value & mask; positions = positions & 63; if (positions === 0) return value; return ((value >> BigInt(positions)) | (value << BigInt(64 - positions))) & mask; } /** @param {bigint} a @param {bigint} b @returns {bigint} */ function AndN(a, b) { return a & b; } /** @param {bigint[]} w @param {int32} k */ function mix(w, k) { w[k & 1] = AndN(w[k & 1] + RotR64n(w[1 - (k & 1)], k), 0xFFFFFFFFFFFFFFFFn); } /** @param {int32} n */ export function f(n) { const w = []; for (let t = 0; t < 2; ++t) { let value = 0n; for (let i = 0; i < 8; ++i) { value = (value << 8n) | BigInt((n + t + i) & 255); } w.push(value); } for (let i = 0; i < 9; ++i) mix(w, i); return Number(AndN(w[0] ^ (w[1] >> 7n), 0xFFFFFFFFn)) | 0; }"
    When it is translated to Go
    Then the package contains "[]uint64"
    And the package does not contain "big.Int"
    And "f" of 1 is 1127986213 and of -1 is 2051818297

  Scenario Outline: A shift of a word by any count is one of uint64
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { const x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n & 0xFFFFFFFFFFFFFFFFn; let s = 0; for (let c = -72; c <= 200; c += 8) s = (s * 31 + Number((x >> BigInt(c + (n & 7))) & 0xFFn)) | 0; return s; }"
    When it is translated to Go for "<profile>"
    Then the package contains "plyShr64("
    And the package does not contain "plyBigRsh"
    And "f" of 1 is 1201743138 and of -1 is -1955216303

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A shift to the left of which the low bits are read is one of uint64
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { const x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n & 0xFFFFFFFFFFFFFFFFn; let s = 0n; for (let c = -72; c <= 200; c += 8) s = (s * 31n + (x << BigInt(c + (n & 7)))) & 0xFFFFFFFFFFFFFFFFn; return Number(s >> 32n) | 0; }"
    When it is translated to Go
    Then the package contains "plyShl64("
    And the package does not contain "plyBigLsh"
    And "f" of 4 is -419264185 and of -1 is -415153804

  Scenario Outline: The low bits of a number need no integer of any size
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { const v = [0, -1, 9007199254740992, 9223372036854774784, 9223372036854775808, 9223372036854777856, -9223372036854775808, -9223372036854777856, 18446744073709551616, 1e300, 27670116110564327424]; let s = 0; for (let i = 0; i < v.length; i++) s = (s * 31 + Number(((BigInt(v[i] * n) & 0xFFFFFFFFFFFFFFFFn) >> 11n) % 1000003n)) | 0; return s; }"
    When it is translated to Go for "<profile>"
    Then the package contains "plyFloatLow64("
    And the package does not contain "big.Float"
    And "f" of 1 is 1576885642 and of -1 is -1818945189

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A number read whole is one of any size
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { const v = [0, -1, 9223372036854774784, 9223372036854775808, -9223372036854777856, 1e30]; let s = 0; for (let i = 0; i < v.length; i++) s = (s * 31 + Number((BigInt(v[i] * n) + 2n ** 70n) % 1000003n)) | 0; return s; }"
    When it is translated to Go
    Then the package contains "plyBigFromFloat64("
    And "f" of 1 is 1025069339 and of -1 is -440513758

  Scenario Outline: A word is gathered from bytes that have a name
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { const b = []; for (let i = 0; i < 8; i++) b.push(n * (i + 3)); let v = 0n; for (let i = 0; i < 8; i++) { const next = b[i] & 255; v = (v << 8n) | BigInt(next); } return Number((v >> 33n) ^ (v & 0xFFFFFFn)) | 0; }"
    When it is translated to Go for "<profile>"
    Then the package does not contain "big.Int"
    And "f" of 1 is 25824137 and of -1 is 2114357771

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: Nine bytes that have a name are more than a word
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { const b = []; for (let i = 0; i < 9; i++) b.push(n * (i + 3)); let v = 0n; for (let i = 0; i < 9; i++) { const next = b[i] & 255; v = (v << 8n) | BigInt(next); } return Number((v >> 45n) & 0xFFFFFFn) | 0; }"
    When it is translated to Go
    Then the package contains "big.Int"
    And "f" of 1 is 1581096 and of -1 is 15722463

  Scenario: A shift that is read whole stays one of any size
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { const x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n & 0xFFFFFFFFFFFFFFFFn; return Number(((x << BigInt((n & 7) + 60)) >> 70n) & 0xFFFFFFFn) | 0; }"
    When it is translated to Go
    Then the package contains "plyBigLsh("
    And "f" of 1 is 213886270 and of -1 is 1486973

  Scenario: Nine bytes are more than a word
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { let value = 0n; for (let i = 0; i < 9; ++i) { value = (value << 8n) | BigInt((n + i) & 255); } return Number((value >> 40n) & 0xFFFFFFFFn) | 0; }"
    When it is translated to Go
    Then the package contains "big.Int"
    And "f" of 1 is 16909060 and of -1 is -16776958

  Scenario: A product whose high bits are read stays a number of any size
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { let p = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n; p = p * p; return Number((p >> 100n) & 0xFFFFFFFFn) | 0; }"
    When it is translated to Go
    Then the package contains "big.Int"
    And "f" of 5 is -1731636786 and of -1 is -1007019335

  Scenario: The state of a generator is held in words
    Given the JavaScript source "/** @param {bigint} a @param {bigint} b @returns {bigint} */ function XorN(a, b) { return a ^ b; } /** @param {bigint} value @param {int32} positions @returns {bigint} */ function RotL64n(value, positions) { const mask = 0xFFFFFFFFFFFFFFFFn; value = value & mask; positions = positions & 63; if (positions === 0) return value; return ((value << BigInt(positions)) | (value >> BigInt(64 - positions))) & mask; } const STEP = [0x9E3779B97F4A7C15n, 0xBF58476D1CE4E5B9n]; let drawn = 0n; class Xoshiro { constructor() { /** @type {bigint} */ this._s0 = 0n; /** @type {bigint} */ this._s1 = 0n; /** @type {bigint} */ this._s2 = 1n; /** @type {bigint} */ this._s3 = 2n; } /** @param {int32} n */ fill(n) { drawn = 0n; this._s0 = (BigInt(n >>> 0) * STEP[0]) & 0xFFFFFFFFFFFFFFFFn; this._s1 = XorN(this._s0, STEP[1]); } /** @returns {bigint} */ _next() { const result = (this._s0 + this._s3) & 0xFFFFFFFFFFFFFFFFn; const t = (this._s1 << 17n) & 0xFFFFFFFFFFFFFFFFn; this._s2 = XorN(this._s2, this._s0); this._s3 = XorN(this._s3, this._s1); this._s1 = XorN(this._s1, this._s2); this._s0 = XorN(this._s0, this._s3); this._s2 = XorN(this._s2, t); this._s3 = RotL64n(this._s3, 45); drawn = (drawn + 1n) & 0xFFFFFFFFFFFFFFFFn; return result; } /** @returns {int32} */ draw() { return Number((this._next() ^ drawn) & 0x7FFFFFFFn) | 0; } } /** @param {int32} n */ export function f(n) { const g = new Xoshiro(); g.fill(n); g.draw(); g.draw(); g.draw(); return g.draw(); }"
    When it is translated to Go
    Then the package does not contain "big.Int"
    And the package contains "s0 uint64"
    And "f" of 1 is 1577987729 and of -1 is 2050310044

  Scenario: A field that takes a negative number stays a number of any size
    Given the JavaScript source "class Box { constructor() { /** @type {bigint} */ this._low = 0n; } /** @param {int32} n */ fill(n) { this._low = BigInt(n) - 9n; } /** @returns {int32} */ read() { return Number(BigInt.asIntN(32, this._low >> 1n)); } } /** @param {int32} n */ export function f(n) { const box = new Box(); box.fill(n); return box.read(); }"
    When it is translated to Go
    Then the package contains "low *big.Int"
    And "f" of 1 is -4 and of -1 is -5

  Scenario: The bytes of a word are read from its low bits
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { let z = BigInt(n >>> 0) * 0x9E3779B97F4A7C15F39Cn; for (let i = 0; i < 3; ++i) { z = z * z + 5n; z = z * 3n; } let s = 0; for (let i = 0; i < 8; ++i) { s = (s * 31 + Number((z >> BigInt(56 - 8 * i)) & 0xFFn)) | 0; } return s; }"
    When it is translated to Go
    Then the package does not contain "big.Int"
    And "f" of 10 is 2081823133 and of -1 is -1432812984

  Scenario: A byte above the word keeps the number
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { let z = BigInt(n >>> 0) * 0x9E3779B97F4A7C15F39Cn; for (let i = 0; i < 3; ++i) { z = z * z + 5n; } return Number((z >> 57n) & 0xFFn) | 0; }"
    When it is translated to Go
    Then the package contains "big.Int"
    And "f" of 10 is 49 and of -1 is 205

  Scenario: A seed of any size is mixed as a word
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { const z = BigInt(n >>> 0) * 0x9E3779B97F4A7C15F39Cn; let m = z * z; m = ((m >> 9n) + 7n) & 0xFFFFFFFFFFFFFFFFn; m = m ^ (m >> 30n); return Number(m & 0xFFFFFFFFn) | 0; }"
    When it is translated to Go
    Then the package contains "big.Int"
    And the package contains ">> 30"
    And "f" of 10 is -144646587 and of -1 is 2128472929

  Scenario: An assignment in a loop starts no variable
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { const z = BigInt(n >>> 0) * 0x9E3779B97F4A7C15F39Cn; let m = z * z; for (let i = 0; i < 3; ++i) { m = m >> 9n; } return Number(m & 0xFFFFFFFFn) | 0; }"
    When it is translated to Go
    Then the package contains "big.Int"
    And the package does not contain ">> 9"
    And "f" of 10 is 606262392 and of -1 is 637189663

  Scenario: At most eight bytes are gathered in a word
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { const b = new Uint8Array((n >>> 0) % 12); for (let k = 0; k < b.length; ++k) { b[k] = n * 7 + k + 200; } let v = 0n; for (let i = 0; i < Math.min(8, b.length); ++i) { v = v | (BigInt(b[i]) << BigInt(i * 8)); } v = v ^ (v >> 31n); return Number(v & 0xFFFFFFFFn) | 0; }"
    When it is translated to Go
    Then the package does not contain "big.Int"
    And "f" of 10 is 993536298 and of -1 is 12829377

  Scenario: At most nine bytes are more than a word
    Given the JavaScript source "/** @param {int32} n */ export function f(n) { const b = new Uint8Array((n >>> 0) % 12); for (let k = 0; k < b.length; ++k) { b[k] = n * 7 + k + 200; } let v = 0n; for (let i = 0; i < Math.min(9, b.length); ++i) { v = v | (BigInt(b[i]) << BigInt(i * 8)); } v = v ^ (v >> 40n); return Number(v & 0xFFFFFFFFn) | 0; }"
    When it is translated to Go
    Then the package contains "big.Int"
    And "f" of 10 is 117775133 and of -1 is 12829377

  Scenario: The methods of a hash call each other with words
    Given the JavaScript source "const M = 0xFFFFFFFFFFFFFFFFn; class City { constructor() { /** @type {bigint} */ this._k = 0x9AE16A3B2F90404Fn; } /** @param {bigint} v @returns {bigint} */ mask(v) { return v & M; } /** @param {bigint} a @param {bigint} b @returns {bigint} */ mul(a, b) { return this.mask(a * b); } /** @param {bigint} v @returns {bigint} */ mix(v) { const w = this.mask(v); return w ^ (w >> 47n); } /** @param {bigint} u @param {bigint} v @returns {bigint} */ hash(u, v) { let a = this.mul(u ^ v, this._k); a = this.mix(a); return this.mul(this.mix(v ^ a), this._k); } } /** @param {int32} n */ export function f(n) { const c = new City(); return Number(c.hash(BigInt(n) * 0x9E3779B97F4A7C15n, BigInt(n) - 7n) >> 33n) | 0; }"
    When it is translated to Go
    Then the package contains "hashWords(u, v uint64) uint64"
    And the package contains "c.mixWords("
    And the package does not contain "maskWords"
    And the package does not contain "mulWords"
    And "f" of 1 is 803473124 and of -1 is 451266587

  Scenario: A method that needs more than 64 bits keeps its numbers
    Given the JavaScript source "const M = 0xFFFFFFFFFFFFFFFFn; class Wide { constructor() { this.n = 0; } /** @param {bigint} a @param {bigint} b @returns {bigint} */ high(a, b) { const p = a * b; return (p >> 100n) & M; } } /** @param {int32} n */ export function f(n) { const w = new Wide(); const a = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n; return Number(w.high(a, a) & 0xFFFFFFFFn) | 0; }"
    When it is translated to Go
    Then the package does not contain "highWords("
    And the package contains "big.Int"
    And "f" of 5 is -1731636786 and of -1 is -1007019335

  Scenario: A public function calls its copy on words
    Given the JavaScript source "const M = 0xFFFFFFFFFFFFFFFFn; /** @param {bigint} v @returns {bigint} */ export function mix(v) { const w = v & M; return w ^ (w >> 7n); } /** @param {int32} n */ export function f(n) { return Number((mix((BigInt(n) * 0x9E3779B97F4A7C15n) & M) >> 5n) & 0xFFFFFFFFn) | 0; } /** @param {int32} n */ export function g(n) { return Number(mix((1n << 64n) + BigInt(n)) & 0xFFFFFFFFn) | 0; }"
    When it is translated to Go
    Then the package contains "mixWords(plyBigLow(v))"
    And "g" of 5 is 5 and of -1 is 0

  Scenario: A public function that reads its number whole has a body of its own
    Given the JavaScript source "const M = 0xFFFFFFFFFFFFFFFFn; /** @param {bigint} v @returns {bigint} */ export function mix(v) { const w = v >> 7n; return w ^ 5n; } /** @param {int32} n */ export function f(n) { return Number((mix((BigInt(n) * 0x9E3779B97F4A7C15n) & M) >> 5n) & 0xFFFFFFFFn) | 0; } /** @param {int32} n */ export function g(n) { return Number(mix((1n << 64n) + BigInt(n)) & 0xFFFFFFFFn) | 0; }"
    When it is translated to Go
    Then the package does not contain "mixWords(plyBigLow(v))"
    And "g" of 5 is 5 and of -1 is -6

  Scenario: A method called on another object stays a call
    Given the JavaScript source "const M = 0xFFFFFFFFFFFFFFFFn; class Mixer { constructor() { this.n = 0; } /** @param {bigint} v @returns {bigint} */ mask(v) { return v & M; } /** @param {Mixer} other @param {bigint} v @returns {bigint} */ with(other, v) { const w = other.mask(v * 3n); return w ^ (w >> 9n); } } /** @param {int32} n */ export function f(n) { const m = new Mixer(); return Number(m.with(new Mixer(), BigInt(n) * 0x9E3779B97F4A7C15n) & 0xFFFFFFFFn) | 0; }"
    When it is translated to Go
    Then the package contains "plyNotNilMixer(other).maskWords(v * 3)"
    And "f" of 5 is -1704465511 and of -1 is -337536124
