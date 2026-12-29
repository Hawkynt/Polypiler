@EndToEnd @Layer.go
Feature: Go backend: integers of any size that are words
  JavaScript has no integer of 64 bits: its hashes compute with BigInt under a mask of 64 bits. Go has one, and the
  translation holds such words in it, across the functions, the loops and the arrays of a module (#3924).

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
