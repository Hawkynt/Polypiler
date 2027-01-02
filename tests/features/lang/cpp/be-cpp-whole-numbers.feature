@EndToEnd @Layer.native
Feature: C++ computes whole numbers with integers
  O0030 in C++ (#3480): the arithmetic of JavaScript numbers that only ever hold whole numbers runs on integers;
  what shows the sign of a zero stays a double.

  Scenario Outline: An index of whole numbers is computed with integers
    Given the whole-number module "const B = [3, 1, 4, 1, 5, 9, 2, 6, 5, 3, 5, 8, 9, 7, 9, 3]; export function f(n) { let s = 0; for (let i = 0; i < 4; i++) s = (s * (n & 15) + B[i * 4 + 1]) | 0; return s; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "(i * 4LL) + 1"
    And the whole-number C++ does not contain "ply_float_to_int"
    And "f" of the whole-number C++ gives 7 for 0 and 1937 for 10

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A value whose negative zero is seen stays a double
    Given the whole-number module "export function f(x) { const p = -(x | 0) % 17; return 1 / p < 0 ? 1 : 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::fmod"
    And "f" of the whole-number C++ gives 1 for 17 and 1 for 0

  Scenario: An index past the largest integer throws
    Given the whole-number module "const B = [3, 1, 4]; export function f(n) { return B[(n | 0) + 1]; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then "f" of the whole-number C++ gives 1 for 0 and 4 for 1
    And "f" of the whole-number C++ throws "index out of range" for 2147483647

  Scenario: The pass is switched off
    Given the whole-number module "const B = [3, 1, 4, 1]; export function f(n) { return B[(n & 1) * 2 + 1]; }"
    When the whole-number module is translated to C++ with "--disable-opt O0030"
    Then the whole-number C++ contains "static_cast<double>"
    And "f" of the whole-number C++ gives 1 for 0 and 1 for 1

  Scenario Outline: A sum converted by a function is a sum of integers
    Given the whole-number module "function ToUint32(value) { return value >>> 0; } export function f(n) { const a = (n | 0) >>> 0; const b = (a ^ 5) >>> 0; return ToUint32(a + b) | 0; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "a + b"
    And the whole-number C++ does not contain "double"
    And "f" of the whole-number C++ gives 5 for 0 and -7 for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A product a double rounds is still rounded
    Given the whole-number module "function ToUint32(value) { return value >>> 0; } export function f(n) { const a = (n | 0) >>> 0; return ToUint32(a * a) | 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "to_uint32(static_cast<double>("
    And "f" of the whole-number C++ gives 0 for -1 and 131073 for 65537

  Scenario Outline: An element that may be missing is a word where it is read as one
    Given the whole-number module "const K = [7, 0xFFFFFFFF]; function ToUint32(value) { return value >>> 0; } export function f(n) { const s = 9; return ToUint32(s + K[n | 0]) | 0; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ does not contain "quiet_NaN"
    And the whole-number C++ does not contain "double"
    And "f" of the whole-number C++ gives <first> for <n> and <second> for <m>

    Examples:
      | profile   | n | first | m  | second |
      | cpp/cpp17 | 0 | 16    | 1  | 8      |
      | cpp/cpp20 | 2 | 0     | -1 | 0      |
      | cpp/cpp23 | 1 | 8     | 2  | 0      |

  Scenario: An element that may be missing stays a NaN where the NaN is seen
    Given the whole-number module "const K = [7, 8]; export function f(n) { const x = K[n | 0] + 1; return x === x ? 1 : 2; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "quiet_NaN"
    And "f" of the whole-number C++ gives 1 for 1 and 2 for 2

  Scenario Outline: A parameter every caller gives whole numbers is an integer
    Given the whole-number module "function word(b, off) { return ((b[off] << 24) | (b[off + 1] << 16) | (b[off + 2] << 8) | b[off + 3]) >>> 0; } /** @param {uint8[]} b @param {int32} n */ function g(b, n) { let t = 0; for (let i = 0; i < n; i++) { t = (t ^ word(b, i * 4)) >>> 0; t = (t + word(b, 4 + i)) >>> 0; } return t; } export function f(n) { return g(new Uint8Array([1, 2, 3, 4, 50, 60, 70, 80, 9]), n | 0) % 65537; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "std::int64_t off"
    And the whole-number C++ does not contain "ply_float_to_int"
    And "f" of the whole-number C++ gives 5654 for 1 and 60790 for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario Outline: A position the loop bounds by a sum is an integer in the function it is passed to
    Given the whole-number module "class C { constructor() { this.least = 2; this.most = 9; } /** @param {uint8[]} b */ _word(b, at) { return (b[at] | (b[at + 1] << 8) | (b[at + 2] << 16) | (b[at + 3] << 24)) >>> 0; } /** @param {uint8[]} b */ run(b) { let pos = 0, h = 0; const n = b.length; const seen = new Int32Array(16); while (pos + 3 < n) { const w = this._word(b, pos); const c = seen[w & 15]; seen[w & 15] = pos; h = (h ^ w ^ c) >>> 0; let m = this.least; while (pos + m < n && b[c + m] === b[pos + m] && m < this.most) ++m; const end = pos + m; ++pos; while (pos < end && pos + 3 < n) { seen[this._word(b, pos) & 15] = pos; ++pos; } pos = end; } return h; } } /** @param {int32} n */ export function f(n) { const b = new Uint8Array(n); for (let i = 0; i < n; i++) b[i] = i >> 1; return new C().run(b) % 65537; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "std::int64_t at"
    And the whole-number C++ does not contain "double at"
    And the whole-number C++ does not contain "ply_float_to_int"
    And "f" of the whole-number C++ gives <first> for <n> and <second> for <m>

    Examples:
      | profile   | n | first | m  | second |
      | cpp/cpp17 | 0 | 0     | 20 | 2819   |
      | cpp/cpp20 | 3 | 0     | 4  | 65280  |
      | cpp/cpp23 | 4 | 65280 | 20 | 2819   |

  Scenario: A position one call passes halved stays a double in that function
    Given the whole-number module "class C { constructor() { this.least = 2; this.most = 9; } /** @param {uint8[]} b */ _word(b, at) { return (b[at] | (b[at + 1] << 8) | (b[at + 2] << 16) | (b[at + 3] << 24)) >>> 0; } /** @param {uint8[]} b */ run(b) { let pos = 0, h = 0; const n = b.length; const seen = new Int32Array(16); while (pos + 3 < n) { const w = this._word(b, pos / 2); const c = seen[w & 15]; seen[w & 15] = pos; h = (h ^ w ^ c) >>> 0; let m = this.least; while (pos + m < n && b[c + m] === b[pos + m] && m < this.most) ++m; const end = pos + m; ++pos; while (pos < end && pos + 3 < n) { seen[this._word(b, pos) & 15] = pos; ++pos; } pos = end; } return h; } } /** @param {int32} n */ export function f(n) { const b = new Uint8Array(n); for (let i = 0; i < n; i++) b[i] = i >> 1; return new C().run(b) % 65537; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "double at"
    And "f" of the whole-number C++ gives 65280 for 4 and 65294 for 20

  Scenario: A parameter one caller gives a fraction stays a double for that caller
    Given the whole-number module "function at(b, off) { return b[off] | 0; } /** @param {int32} n */ export function f(n) { const b = new Uint8Array([10, 20, 30, 40, 50, 60]); let t = at(b, n / 2) * 100; for (let i = 0; i < 3; i++) t += at(b, i * 2); return t; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "double off"
    And the whole-number C++ contains "std::int32_t off"
    And "f" of the whole-number C++ gives 1090 for 0 and 90 for 1

  Scenario: A function that only returns whole numbers returns an integer
    Given the whole-number module "const S = [7, 1, 250, 3]; function sbox(i) { return S[i & 3]; } /** @param {int32} n */ export function f(n) { let a = n >>> 0, b = 0; for (let r = 0; r < 3; r++) { b = sbox((a + r) >>> 0); b = (b << 8) >>> 0; a = (a ^ b) >>> 0; b = sbox((b >>> 8) >>> 0); a = (a + b) >>> 0; } return a % 65537; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ does not contain "double sbox"
    And "f" of the whole-number C++ gives 1801 for 0 and 268 for 5

  Scenario: A function that may return a fraction returns a double
    Given the whole-number module "function half(i) { return i / 2; } /** @param {int32} n */ export function f(n) { let t = 0; for (let i = 0; i < 4; i++) t = (t * 3 + (half(i + n) >>> 0)) >>> 0; return t; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "double half"
    And "f" of the whole-number C++ gives 4 for 0 and 84 for 4

  Scenario: A position stepped in every read, from a constant of the module on, is an integer
    Given the whole-number module "const HALF = 9; const START = Math.floor(HALF / 4); /** @param {uint8[]} ek */ function g(ek) { let t = 0; let k = START; for (let r = 0; r < HALF / 3; r++) { t = (t * 3 + ek[k++]) | 0; t = (t * 5 + ek[k++]) | 0; } return t; } /** @param {int32} n */ export function f(n) { return g(new Uint8Array([1, 2, 3, 4, 50, 60, 70, n])); }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ does not contain "double k"
    And "f" of the whole-number C++ gives 9276 for 1 and 9284 for 9

  Scenario: A counter below a fraction whose remainder is an index is an integer
    Given the whole-number module "const T = [3, 1, 4, 1, 5, 9, 2, 6]; /** @param {int32} n */ export function f(n) { const x = (n & 15) / 2; let s = 0; for (let i = 0; i < x; i++) { const b = T[(i + 1) % 8]; s = (s * 3 + b) | 0; } return s; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::int64_t i = 0LL"
    And the whole-number C++ does not contain "std::fmod"
    And "f" of the whole-number C++ gives 0 for 0 and 71 for 7

  Scenario: A counter nothing reads as an integer stays a double
    Given the whole-number module "/** @param {int32} n */ export function f(n) { const x = (n & 15) / 2; let s = 0; for (let i = 0; i < x; i++) s += i / 4; return Math.floor(s * 100) | 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "double i = 0.0"
    And "f" of the whole-number C++ gives 0 for 0 and 150 for 7

  Scenario: A key repeated by its length is indexed by integers
    Given the whole-number module "/** @param {uint8[]} key */ function g(key) { let s = 0; for (let i = 0; i < 7; i++) { const b = key[i % key.length]; s = (s * 3 + b) | 0; } return s; } /** @param {int32} n */ export function f(n) { return g(new Uint8Array([n, 7, 9])); }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ does not contain "std::fmod"
    And "f" of the whole-number C++ gives 3277 for 1 and 7819 for 7

  Scenario: A remainder by 0 is unequal to every number
    Given the whole-number module "/** @param {int32} n */ export function f(n) { return 14 % n !== 0 ? 1 : 2; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "(n == 0) ||"
    And the whole-number C++ does not contain "std::fmod"
    And "f" of the whole-number C++ gives 1 for 0 and 2 for 7

  Scenario: A word of a remainder by 0 is 0
    Given the whole-number module "export function f(n) { return (7 % (n | 0)) | 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "(n == 0) ? 0 : ply_rem<std::int32_t>(7, n)"
    And "f" of the whole-number C++ gives 0 for 0 and 3 for 4

  Scenario: The count of a rotation that may be -0 is an integer
    Given the whole-number module "/** @param {uint32} low @param {uint32} high @param {int32} positions */ function rot(low, high, positions) { positions %= 64; if (positions === 0) return low; if (positions === 32) return high; if (positions < 32) return ((low << positions) | (high >>> (32 - positions))) >>> 0; positions -= 32; return ((high << positions) | (low >>> (32 - positions))) >>> 0; } /** @param {int32} n */ export function f(n) { return rot(0x12345678, 0x9ABCDEF0, n); }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ does not contain "std::fmod"
    And the whole-number C++ does not contain "double"
    And "f" of the whole-number C++ gives 305419896 for -64 and 152709948 for 63

  Scenario: A remainder whose zero a quotient sees stays a double
    Given the whole-number module "/** @param {int32} n */ export function f(n) { const r = n % 8; return 1 / r < 0 ? 1 : 2; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::fmod"
    And "f" of the whole-number C++ gives 1 for -8 and 2 for 8

  Scenario Outline: A remainder nobody asks for the sign of its zero is one of integers
    Given the whole-number module "function byte(value) { const r = Math.trunc(value) % 256; return r < 0 ? r + 256 : r; } export function f(n) { return byte(n | 0) | 0; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ does not contain "double"
    And "f" of the whole-number C++ gives 0 for -256 and 255 for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The zero of a remainder is seen through the function
    Given the whole-number module "function byte(value) { const r = Math.trunc(value) % 256; return r < 0 ? r + 256 : r; } export function f(n) { return 1 / byte(n | 0) < 0 ? 1 : 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::fmod"
    And "f" of the whole-number C++ gives 1 for -256 and 0 for 256

  Scenario Outline: The length of a field is divided by a field with integers
    Given the whole-number module "class Block { constructor(size) { this.size = size | 0; this.data = [1, 2, 3, 4]; } odd() { if (this.data.length === 0) return 2; return this.data.length % this.size !== 0 ? 1 : 0; } } export function f(n) { return new Block(n).odd(); }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "(this->size == 0) || ((static_cast<std::int32_t>(this->data.size()) % this->size) != 0)"
    And "f" of the whole-number C++ gives 1 for 0 and 0 for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario Outline: The count of what a block holds is an integer
    Given the whole-number module "class Absorber { /** @param {int32} size */ constructor(size) { if (!(size > 0)) throw new Error('size'); /** @type {int32} */ this._size = size; /** @type {uint8[]} */ this._held = new Array(64).fill(0); this._pending = 0; } /** @param {uint8[]} data */ absorb(data) { const size = this._size; const total = data.length; let offset = 0; while (offset < total) { if (this._pending === size) this._pending = 0; const take = Math.min(size - this._pending, total - offset); for (let i = 0; i < take; i++) this._held[this._pending + i] = data[offset + i]; this._pending += take; offset += take; } } count() { return this._pending; } } /** @param {int32} n */ export function f(n) { const a = new Absorber(8); a.absorb(new Uint8Array(n)); return a.count() | 0; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ does not contain "double offset"
    And the whole-number C++ does not contain "ply_fmin"
    And the whole-number C++ contains "for (std::int32_t i = 0; i < take; ++i)"
    And "f" of the whole-number C++ gives 5 for 5 and 3 for 19

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario Outline: The count of a block filled from a list is an integer
    Given the whole-number module "class Absorber { /** @param {int32} size */ constructor(size) { if (!(size > 0)) throw new Error('size'); /** @type {int32} */ this._size = size; /** @type {uint8[]} */ this._held = new Array(64).fill(0); this._pending = 0; } /** @param {uint8[]} data */ absorb(data) { const size = this._size; const total = data.length; let offset = 0; while (offset < total) { if (this._pending === size) this._pending = 0; const take = Math.min(size - this._pending, total - offset); for (let i = 0; i < take; i++) this._held[this._pending + i] = data[offset + i]; this._pending += take; offset += take; } } clear() { this._pending = 0; } count() { return this._pending * 100 + this._held[1]; } } /** @param {int32} n */ export function f(n) { const d = []; for (let i = 0; i < n; ++i) d.push((i * 3) & 255); const a = new Absorber(8); a.absorb(d); return a.count() | 0; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ does not contain "double offset"
    And the whole-number C++ does not contain "ply_fmin"
    And the whole-number C++ contains "for (std::int32_t i = 0; i < take; ++i)"
    And "f" of the whole-number C++ gives 503 for 5 and 351 for 19

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A call that may empty the block keeps its count a double
    Given the whole-number module "class Absorber { /** @param {int32} size */ constructor(size) { if (!(size > 0)) throw new Error('size'); /** @type {int32} */ this._size = size; /** @type {uint8[]} */ this._held = new Array(64).fill(0); this._pending = 0; } /** @param {uint8[]} data */ absorb(data) { const size = this._size; const total = data.length; let offset = 0; while (offset < total) { if (this._pending === size) this._pending = 0; const take = Math.min(size - this._pending, total - offset); for (let i = 0; i < take; i++) this._held[this._pending + i] = data[offset + i]; if (offset === 1000) this.clear(); this._pending += take; offset += take; } } clear() { this._pending = 0; } count() { return this._pending * 100 + this._held[1]; } } /** @param {int32} n */ export function f(n) { const d = []; for (let i = 0; i < n; ++i) d.push((i * 3) & 255); const a = new Absorber(8); a.absorb(d); return a.count() | 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "double offset"
    And "f" of the whole-number C++ gives 503 for 5 and 351 for 19

  Scenario: The count of a block whose size may be negative stays a double
    Given the whole-number module "class Absorber { /** @param {int32} size */ constructor(size) { /** @type {int32} */ this._size = size; /** @type {uint8[]} */ this._held = new Array(64).fill(0); this._pending = 0; } /** @param {uint8[]} data */ absorb(data) { const size = this._size; const total = data.length; let offset = 0; while (offset < total) { if (this._pending === size) this._pending = 0; const take = Math.min(size - this._pending, total - offset); for (let i = 0; i < take; i++) this._held[this._pending + i] = data[offset + i]; this._pending += take; offset += take; } } count() { return this._pending; } } /** @param {int32} n */ export function f(n) { const a = new Absorber(8); a.absorb(new Uint8Array(n)); return a.count() | 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "double offset"
    And "f" of the whole-number C++ gives 5 for 5 and 3 for 19

  Scenario Outline: The start and the length of a slice have no clamp that does nothing
    Given the whole-number module "/** @param {uint8[]} a */ function head(a) { return a.slice(0, 4); } /** @param {int32} n */ export function f(n) { return head(new Uint8Array(n)).length; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ does not contain "std::min<std::int32_t>(0,"
    And the whole-number C++ does not contain "std::max<std::int32_t>("
    And "f" of the whole-number C++ gives 3 for 3 and 4 for 9

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A slice that ends before it starts keeps its clamp
    Given the whole-number module "/** @param {uint8[]} a */ function none(a) { return a.slice(4, 2); } /** @param {int32} n */ export function f(n) { return none(new Uint8Array(n)).length; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::max<std::int32_t>("
    And "f" of the whole-number C++ gives 0 for 3 and 0 for 9

  Scenario Outline: A remainder and a quotient read as doubles are ones of integers
    Given the whole-number module "/** @param {int32} n */ export function f(n) { let s = 0; for (let i = 0; i < 300; i++) s += (i % 251) / 4 + Math.floor(i / 7); return Math.floor(s * n) | 0; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "static_cast<double>(i % 251)"
    And the whole-number C++ contains "static_cast<double>(i / 7)"
    And the whole-number C++ does not contain "std::fmod(static_cast<double>"
    And "f" of the whole-number C++ gives 14416 for 1 and 43250 for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A quotient in a variable is an integer
    Given the whole-number module "const T = [3, 1, 4, 1, 5, 9, 2, 6]; /** @param {int32} n */ export function f(n) { let s = 0; for (let i = 0; i < 25; i++) { const y = Math.floor(i / 5); s = (s * 3 + T[(y + 5 * ((2 * i + 3 * y) % 5)) % 8] + n) | 0; } return s; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::int32_t y = i / 5"
    And the whole-number C++ does not contain "std::floor"
    And the whole-number C++ does not contain "std::fmod(static_cast<double>"
    And "f" of the whole-number C++ gives -217501063 for 1 and 159904390 for -2

  Scenario: A quotient of a number that may be below zero is rounded down
    Given the whole-number module "/** @param {int32} n */ export function f(n) { return Math.floor((Math.floor(n / 7) / 4) * 100) | 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::floor(static_cast<double>(n) / 7.0)"
    And "f" of the whole-number C++ gives -25 for -1 and 100 for 30

  Scenario: A remainder read as a double by a number that may be 0 stays one
    Given the whole-number module "/** @param {int32} n */ export function f(n) { const r = (9 % n) / 2; return r !== r ? -1 : Math.floor(r * 10) | 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::fmod(9.0, "
    And "f" of the whole-number C++ gives -1 for 0 and 20 for 5

  Scenario: The truth of a remainder is a test of an integer
    Given the whole-number module "function g(t) { return (t.length % 2 ? '0' + t : t).length; } /** @param {int32} n */ export function f(n) { return g('abcdef'.slice(n)); }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ does not contain "std::fabs"
    And the whole-number C++ does not contain "std::fmod"
    And "f" of the whole-number C++ gives 6 for 0 and 6 for 1

  Scenario Outline: A position in a field is an integer
    Given the storing module "class R { constructor(d) { this._d = d; this._pos = 0; } next() { if (this._pos >= this._d.length) this._pos = 0; return this._d[this._pos++]; } } export function f(n) { const r = new R([n & 255, 2, 3]); let s = 0; for (let i = 0; i < 5; i++) s = s * 3 + r.next(); return s; }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ contains "ply_post_inc(this->pos)"
    And the storing C++ has 0 "ply_float_to_int"
    And "f" of the storing C++ gives 83 for 0 and 503 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A field that is halved stays a double
    Given the storing module "class H { constructor(n) { this._x = n; } half() { this._x = this._x / 2; this._x++; return this._x; } } export function f(n) { return new H(n).half() * 2; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ has 0 "std::int64_t"
    And "f" of the storing C++ gives 2 for 0 and 7 for 5

  Scenario Outline: A counter is an integer beside one of its name that is none
    Given the whole-number module "const A = [3, 1, 4, 1, 5, 9, 2, 6]; export function f(n) { const h = (n & 7) / 2; let t = 0; for (let i = h; i < 6; i++) t = (t * 3 + i * 2) | 0; for (let i = 0; i < h; i++) t = (t * 7 + A[i]) | 0; return t; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "for (double i = h; i < 6.0; ++i) {"
    And the whole-number C++ contains "for (std::int64_t i_2 = 0LL; static_cast<double>(i_2) < h; "
    And "f" of the whole-number C++ gives 358 for 0 and 81106 for 5
    And "f" of the whole-number C++ gives 243608 for 7 and 30342 for -2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: Two counters of fractions stay doubles
    Given the whole-number module "export function f(n) { const h = (n & 7) / 2; let t = 0; for (let i = h; i < 6; i++) t = (t * 3 + i * 2) | 0; for (let i = h; i < 5; i++) t = (t * 5 + i * 4) | 0; return t; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ does not contain "std::int64_t i"
    And "f" of the whole-number C++ gives 1119526 for 0 and 29838 for 5
    And "f" of the whole-number C++ gives 2613 for 7 and 2276 for -2

  Scenario Outline: The position of a block is an integer and its loop a for
    Given the whole-number module "function sum(b) { let s = b.length; for (let i = 0; i < b.length; i++) s = (s * 3 + b[i]) | 0; return s; } export function f(n) { const size = n | 0, d = []; for (let k = 0; k < 20; k++) d.push(k * 7 & 255); let t = 0; for (let i = 0; i < d.length; i += size) { t = (t * 5 + sum(d.slice(i, i + size))) | 0; } return t; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "for (std::int64_t i = 0LL; i < static_cast<std::int32_t>(d.size()); i += size) {"
    And the whole-number C++ contains ", i, i + size)"
    And "f" of the whole-number C++ gives -872587722 for 1 and 882384 for 7
    And "f" of the whole-number C++ gives -1471850678 for 20 and -1471850678 for 2147483647

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A position that is divided stays a double
    Given the whole-number module "function sum(b) { let s = b.length; for (let i = 0; i < b.length; i++) s = (s * 3 + b[i]) | 0; return s; } export function f(n) { const size = n | 0, d = []; for (let k = 0; k < 20; k++) d.push(k * 7 & 255); let t = 0; for (let i = 0; i < d.length; i += size) { t = (t * 5 + sum(d.slice(i, i + size)) + i / size) | 0; } return t; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "for (double i = 0.0; "
    And "f" of the whole-number C++ gives 882391 for 7 and -1471850678 for 20
