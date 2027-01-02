@EndToEnd @Layer.native
Feature: C++ computes the 64-bit words of BigInt in std::uint64_t
  JavaScript has no integer of 64 bits: its hashes compute with BigInt under a mask of 64 bits. C++ has one, and the
  translation holds such words in it, across the functions, the loops and the arrays of a module.

  Scenario Outline: The round of a hash is computed on words
    Given the word module "/** @param {bigint} value @param {int32} positions @returns {bigint} */ function RotR64n(value, positions) { const mask = 0xFFFFFFFFFFFFFFFFn; value = value & mask; positions = positions & 63; if (positions === 0) return value; return ((value >> BigInt(positions)) | (value << BigInt(64 - positions))) & mask; } /** @param {bigint} a @param {bigint} b @returns {bigint} */ function AndN(a, b) { return a & b; } export function f(n) { let a = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n; for (let i = 0; i < 8; ++i) { a = AndN(a + RotR64n(a, 14), 0xFFFFFFFFFFFFFFFFn); } return Number(AndN(a, 0xFFFFFFFFn)) | 0; }"
    When the word module is translated to C++ with "--profile <profile>"
    Then the word C++ does not contain "PlyBigInt"
    And the word C++ contains "<rotation>"
    And "f" of the word C++ gives -229734935 for 1 and -883159077 for -1

    Examples:
      | profile   | rotation          |
      | cpp/cpp17 | std::uint64_t a = |
      | cpp/cpp20 | std::rotr(        |
      | cpp/cpp23 | std::rotr(        |

  Scenario: Words gathered byte by byte fill an array of words
    Given the word module "export function f(n) { const words = new Array(2); for (let t = 0; t < 2; ++t) { let value = 0n; for (let i = 0; i < 8; ++i) { value = (value << 8n) | BigInt((n + t + i) & 255); } words[t] = value; } return Number(((words[0] >> 7n) ^ words[1]) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "std::array<std::uint64_t, 2> words"
    And the word C++ does not contain "PlyBigInt"
    And "f" of the word C++ gives 235734023 for 1 and 200205 for -1

  Scenario: Nine bytes are more than a word
    Given the word module "export function f(n) { let value = 0n; for (let i = 0; i < 9; ++i) { value = (value << 8n) | BigInt((n + i) & 255); } return Number((value >> 40n) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "PlyBigInt value"
    And "f" of the word C++ gives 16909060 for 1 and -16776958 for -1

  Scenario: A product whose high bits are read stays a number of any size
    Given the word module "export function f(n) { let p = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n; p = p * p; return Number((p >> 100n) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "PlyBigInt p"
    And "f" of the word C++ gives -1731636786 for 5 and -1007019335 for -1

  Scenario: Without O0062 the numbers are of any size
    Given the word module "export function f(n) { let value = 0n; for (let i = 0; i < 8; ++i) { value = (value << 8n) | BigInt((n + i) & 255); } return Number((value >> 32n) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile cpp/cpp20 --disable-opt O0062"
    Then the word C++ contains "PlyBigInt value"
    And "f" of the word C++ gives 16909060 for 1 and -16776958 for -1

  Scenario Outline: The state of a generator is held in words
    Given the word module "const M = 0xFFFFFFFFFFFFFFFFn; let calls = 0n; /** @param {bigint} z @returns {bigint} */ export function mix(z) { z = z & M; z = ((z ^ (z >> 30n)) * 0xBF58476D1CE4E5B9n) & M; return z ^ (z >> 27n); } class Generator { constructor() { /** @type {bigint} */ this._state = 0n; } /** @param {int32} n */ seed(n) { this._state = 0n; for (let i = 0; i < 8; ++i) this._state = this._state | (BigInt((n + i) & 255) << BigInt(i * 8)); } /** @returns {bigint} */ _next() { this._state = (this._state + 0x9E3779B97F4A7C15n) & M; calls = (calls + 1n) & M; return mix(this._state); } } export function f(n) { const g = new Generator(); g.seed(n | 0); let sum = 0n; for (let i = 0; i < 4; ++i) sum = (sum + g._next()) & M; return Number((sum ^ calls) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile <profile>"
    Then the word C++ does not contain "PlyBigInt state"
    And the word C++ contains "std::uint64_t state{}"
    And the word C++ contains "std::uint64_t ply_g_calls = 0ULL"
    And the word C++ contains "std::uint64_t next()"
    And the word C++ contains "PlyBigInt mix(const PlyBigInt& z)"
    And the word C++ contains "static std::uint64_t mix_words(std::uint64_t z)"
    And "f" of the word C++ gives -2066135931 for 1 and 456218897 for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A public field and a public method keep their types
    Given the word module "class Counter { constructor() { /** @type {bigint} */ this.total = 0n; } /** @param {bigint} v @returns {bigint} */ add(v) { const z = (this.total + v) & 0xFFFFFFFFFFFFFFFFn; this.total = z ^ (z >> 1n); return this.total; } } export function f(n) { const c = new Counter(); c.add(BigInt(n >>> 0)); return Number(c.add(0xFFFFFFFFFFFFFFFEn) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "PlyBigInt total{}"
    And the word C++ contains "PlyBigInt add(const PlyBigInt& v)"
    And "f" of the word C++ gives 0 for 1 and 1073741825 for -1

  Scenario: A field whose high bits are read stays a number of any size
    Given the word module "class Wide { constructor() { /** @type {bigint} */ this._p = 1n; } /** @param {bigint} v */ _take(v) { this._p = this._p * v; } /** @returns {bigint} */ _high() { return this._p >> 100n; } } export function f(n) { const w = new Wide(); w._take(BigInt(n >>> 0) * 0x9E3779B97F4A7C15n); w._take(0x9E3779B97F4A7C15n); return Number(w._high() & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "PlyBigInt p{}"
    And "f" of the word C++ gives 102533220 for 1 and 1643040730 for -1

  Scenario Outline: The state of a hash in an array is held in words
    Given the word module "const M = 0xFFFFFFFFFFFFFFFFn; /** @param {bigint} x @param {int32} n @returns {bigint} */ function rot(x, n) { return ((x << BigInt(n)) | (x >> BigInt(64 - n))) & M; } class Sip { constructor() { /** @type {bigint[]} */ this._v = [1n, 2n, 3n, 4n]; } /** @param {bigint[]} v */ _round(v) { v[0] = (v[0] + v[1]) & M; v[1] = rot(v[1], 13) ^ v[0]; v[2] = (v[2] + v[3]) & M; v[3] = rot(v[3], 16) ^ v[2]; } /** @param {int32} n @returns {bigint} */ _run(n) { this._v[3] = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n & M; for (let i = 0; i < 4; ++i) this._round(this._v); return this._v[0] ^ this._v[1] ^ this._v[2] ^ this._v[3]; } } export function f(n) { return Number((new Sip()._run(n | 0) >> 7n) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile <profile>"
    Then the word C++ does not contain "std::vector<PlyBigInt>"
    And the word C++ contains "std::vector<std::uint64_t> v{};"
    And the word C++ contains "void round(std::vector<std::uint64_t>& v)"
    And "f" of the word C++ gives -216117738 for 1 and 1165784090 for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An array in a public field keeps its type
    Given the word module "class Lanes { constructor() { /** @type {bigint[]} */ this.lanes = [1n, 2n]; } /** @param {int32} n */ step(n) { this.lanes[0] = (this.lanes[0] * 0x9E3779B97F4A7C15n + BigInt(n >>> 0)) & 0xFFFFFFFFFFFFFFFFn; this.lanes[1] = this.lanes[0] ^ (this.lanes[1] >> 3n); } } export function f(n) { const s = new Lanes(); s.step(n | 0); s.step(n | 0); return Number((s.lanes[1] >> 5n) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "std::vector<PlyBigInt> lanes{};"
    And "f" of the word C++ gives 1528028370 for 1 and 1074308241 for -1

  Scenario: An array with an element of more than a word stays one of any size
    Given the word module "class Wide { constructor() { /** @type {bigint[]} */ this._p = [1n, 1n]; } /** @param {bigint[]} p @param {bigint} v */ _take(p, v) { p[0] = p[0] * v; p[1] = p[0] >> 100n; } /** @returns {bigint} */ _high() { return this._p[1]; } /** @param {bigint} v */ _go(v) { this._take(this._p, v); } } export function f(n) { const w = new Wide(); w._go(BigInt(n >>> 0) * 0x9E3779B97F4A7C15n); w._go(0x9E3779B97F4A7C15n); return Number(w._high() & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "std::vector<PlyBigInt> p{};"
    And "f" of the word C++ gives 102533220 for 1 and 1643040730 for -1

  Scenario Outline: A number of which the low 64 bits are read behind a shift is a word
    Given the word module "export function f(n) { const x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n; return Number(((x >> 8n) ^ (x >> 32n)) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile <profile>"
    Then the word C++ contains "std::uint64_t x = "
    And the word C++ does not contain "PlyBigInt x"
    And "f" of the word C++ gives 659043269 for 1 and -1164724264 for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The eight bytes of a number are read from a word
    Given the word module "export function f(n) { const x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n; let r = 0; for (let i = 0; i < 8; ++i) r = (r * 31 + Number((x >> BigInt(i * 8)) & 0xFFn)) | 0; return r; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "std::uint64_t x = "
    And the word C++ does not contain "PlyBigInt x"
    And "f" of the word C++ gives -1432908061 for 1 and -1449733032 for -1

  Scenario: A read of the bit above the word keeps the number
    Given the word module "export function f(n) { const x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n; return Number((x >> 33n) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "PlyBigInt x = "
    And the word C++ does not contain "std::uint64_t x"
    And "f" of the word C++ gives 1327217884 for 1 and 1888059693 for -1

  Scenario: A ninth byte keeps the number
    Given the word module "export function f(n) { const x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n; let r = 0; for (let i = 0; i < 9; ++i) r = (r * 31 + Number((x >> BigInt(i * 8)) & 0xFFn)) | 0; return r; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "PlyBigInt x = "
    And the word C++ does not contain "std::uint64_t x"
    And "f" of the word C++ gives -1470476931 for 1 and -1992050848 for -1

  Scenario Outline: A variable is a word from the value on that is one
    Given the word module "export function f(n) { let x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n; const high = Number((x >> 64n) & 0xFFFFFFFFn); x = (x ^ 0x1234n) & 0xFFFFFFFFFFFFFFFFn; x = (x ^ (x >> 29n)) & 0xFFFFFFFFFFFFFFFFn; x = (x * 5n + (x >> 7n)) & 0xFFFFFFFFFFFFFFFFn; return (Number((x >> 32n) & 0xFFFFFFFFn) ^ high) | 0; }"
    When the word module is translated to C++ with "--profile <profile>"
    Then the word C++ contains "PlyBigInt x = "
    And the word C++ contains "std::uint64_t x_2 = "
    And the word C++ contains "x_2 = static_cast<std::uint64_t>((x_2 ^ (x_2 >> 29))"
    And "f" of the word C++ gives 408014759 for 1 and -115980181 for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A variable whose wide value comes around the loop stays one number
    Given the word module "export function f(n) { let x = BigInt(n >>> 0); for (let i = 0; i < 3; ++i) { x = x ^ (x >> 29n); x = x * 0x9E3779B97F4A7C15n; } return Number((x >> 100n) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "PlyBigInt x = "
    And the word C++ does not contain "std::uint64_t x"
    And "f" of the word C++ gives -1753070034 for 1 and -588993250 for -1

  Scenario Outline: A count computed of whole numbers is an integer
    Given the word module "export function f(n) { const x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n; let r = 0; for (let i = 0; i < 16; ++i) r = (r * 31 + Number((x >> BigInt((i % 8) * 8)) & 0xFFn)) | 0; return r; }"
    When the word module is translated to C++ with "--profile <profile>"
    Then the word C++ contains "x >> ((i % 8) * 8)"
    And the word C++ does not contain "PlyBigInt"
    And "f" of the word C++ gives 1013942982 for 1 and 10473648 for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A remainder that reaches a ninth byte keeps the number
    Given the word module "export function f(n) { const x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n; let r = 0; for (let i = 0; i < 16; ++i) r = (r * 31 + Number((x >> BigInt((i % 9) * 8)) & 0xFFn)) | 0; return r; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "PlyBigInt x = "
    And "f" of the word C++ gives -1063055106 for 1 and 2046205513 for -1

  Scenario Outline: An index cut from a word is an integer
    Given the word module "/** @param {bigint} v @returns {int32} */ function num(v) { /** @type {int32} */ const n = Number(v); return n; } const T = [3n, 5n, 7n, 9n, 1n, 2n, 4n, 8n]; export function f(n) { const x = (BigInt(n >>> 0) * 0x9E3779B97F4A7C15n) & 0xFFFFFFFFFFFFFFFFn; return Number((T[num(x & 7n)] ^ (x >> BigInt(num(x & 15n) + 2))) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile <profile>"
    Then the word C++ does not contain "double"
    And the word C++ does not contain "ply_js_integer"
    And "f" of the word C++ gives 1929286906 for 1 and 316409253 for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A number of 33 bits is not cut to 32
    Given the word module "export function f(n) { const x = (BigInt(n >>> 0) * 0x9E3779B97F4A7C15n) & 0xFFFFFFFFFFFFFFFFn; const a = Number(x & 0x1FFFFFFFFn); return (a / 3) | 0; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "8589934591"
    And "f" of the word C++ gives 2143518385 for 1 and -2143518386 for -1

  Scenario: An offset in a loop is an int where every value fits
    Given the word module "export function f(n) { const b = new Array(64); for (let i = 0; i < 64; i++) b[i] = (n + i) & 255; let r = 0; for (let i = 0; i < 8; i++) { const at = i * 8; r = (r * 31 + b[at + 3]) | 0; } return r; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "std::int32_t at = i_2 * 8;"
    And "f" of the word C++ gives 1040974368 for 1 and 16146720 for -1

  Scenario: An offset beyond the last int stays wide
    Given the word module "export function f(n) { const b = new Array(64); for (let i = 0; i < 64; i++) b[i] = (n + i) & 255; let r = 0; for (let i = 0; i < 268435458; i += 134217729) { const at = i * 8; r = (r + at % 1000003 + b[at % 64]) | 0; } return r; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "std::int64_t at = "
    And "f" of the word C++ gives 738623 for 1 and 738875 for -1

  Scenario Outline: An exported function another exported one calls takes words where it is given words
    Given the word module "const M = 0xFFFFFFFFFFFFFFFFn; /** @param {bigint[]} x @param {bigint[]} k @returns {bigint[]} */ export function add(x, k) { return [(x[0] + k[0]) & M, x[1] ^ (k[1] >> 1n)]; } /** @param {bigint[]} x @returns {bigint[]} */ export function twice(x) { return add(x, x); } export function f(n) { let s = [BigInt(n >>> 0), 5n]; for (let i = 0; i < 4; ++i) { s = add(s, [0x9E3779B97F4A7C15n, BigInt((n + i) >>> 0)]); s = [s[1] ^ (s[0] >> 7n), s[0]]; } return Number((s[0] ^ s[1]) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile <profile>"
    Then the word C++ contains "std::array<std::uint64_t, 2> add_words("
    And the word C++ contains "s = add_words(s, "
    And "f" of the word C++ gives 970239787 for 1 and 1265025120 for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A number that outgrows a word keeps its type in the copy as well
    Given the word module "/** @param {bigint[]} x @param {bigint[]} k @returns {bigint[]} */ export function add(x, k) { return [x[0] + k[0], x[1] ^ (k[1] >> 1n)]; } export function f(n) { let s = [BigInt(n >>> 0), 5n]; for (let i = 0; i < 4; ++i) { s = add(s, [0x9E3779B97F4A7C15n, BigInt((n + i) >>> 0)]); s = [s[1] ^ (s[0] >> 7n), s[0] * 3n]; } return Number((s[0] ^ (s[1] >> 40n)) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "static std::vector<PlyBigInt> add_words(const std::vector<PlyBigInt>& x, const std::array<std::uint64_t, 2>& k)"
    And "f" of the word C++ gives 2139911331 for 1 and 1741181572 for -1

  Scenario Outline: Numbers of an array a BigInt is made of are integers
    Given the word module "/** @param {bigint} v @returns {number} */ function low(v) { return Number(v & 0xFFn); } export function f(n) { const x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n & 0xFFFFFFFFFFFFFFFFn; const b = new Array(8); for (let i = 0; i < 8; ++i) b[i] = low(x >> BigInt(i * 8)); const o = new Array(8); for (let i = 0; i < 5; ++i) o[i] = b[i + 3]; for (let i = 0; i < 3; ++i) o[i + 5] = b[i]; let w = 0n; for (let j = 0; j < 8; ++j) w = (w | BigInt(o[j]) << BigInt(j * 8)) & 0xFFFFFFFFFFFFFFFFn; return Number((w >> 3n) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile <profile>"
    Then the word C++ contains "std::array<std::int32_t, 8> o"
    And the word C++ does not contain "of_double"
    And the word C++ does not contain "ply_js_integer"
    And "f" of the word C++ gives -957401297 for 1 and 576736112 for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: Numbers that may have a fraction are still tested
    Given the word module "export function f(n) { const b = new Array(4); for (let i = 0; i < 4; ++i) b[i] = ((n & 255) + i * 4) / 4; try { let w = 0n; for (let j = 0; j < 4; ++j) w = w * 1000n + BigInt(b[j]); return Number(w & 0xFFFFFFFFn) | 0; } catch (e) { return -7; } }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "ply_js_integer(b[j])"
    And "f" of the word C++ gives -7 for 1 and -7 for -1

  Scenario Outline: A BigInt of a number beside 2^63 is exact
    Given the word module "const T = [0, -0, 9007199254740992, 9223372036854774784, 9223372036854775808, 9223372036854777856, -9223372036854775808, -9223372036854777856, 1e300, -3]; export function f(n) { let r = 0; for (let i = 0; i < 10; ++i) { const b = BigInt(T[i] * (n > 2 ? 2 : 1)); r = (r * 31 + Number((b ^ (b >> 40n) ^ (b >> 64n)) & 0xFFFFn)) | 0; } return r; }"
    When the word module is translated to C++ with "--profile <profile>"
    Then the word C++ contains "PlyBigInt::of_double("
    And "f" of the word C++ gives 1918973021 for 1 and -1555362757 for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario Outline: A word a loop takes apart byte by byte is one
    Given the word module "export function f(n) { const x = BigInt(n | 0) * 0x9E3779B97F4A7C15F39Cn; const v = [x, x * x - 5n]; let r = 0; for (let i = 0; i < v.length; ++i) { let w = v[i]; for (let j = 0; j < 8; ++j) { r = (r * 31 + Number(w & 0xFFn)) | 0; w = w >> 8n; } } return r; }"
    When the word module is translated to C++ with "--profile <profile>"
    Then the word C++ contains "for (std::uint64_t w : v)"
    And the word C++ does not contain "PlyBigInt"
    And "f" of the word C++ gives -1604157401 for 1 and 1027320096 for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A ninth byte a loop shifts out of the number keeps it
    Given the word module "export function f(n) { const x = BigInt(n | 0) * 0x9E3779B97F4A7C15F39Cn; const v = [x, x * x - 5n]; let r = 0; for (let i = 0; i < v.length; ++i) { let w = v[i]; for (let j = 0; j < 9; ++j) { r = (r * 31 + Number(w & 0xFFn)) | 0; w = w >> 8n; } } return r; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "for (PlyBigInt w : v)"
    And "f" of the word C++ gives -146165635 for 1 and 538284485 for -1

  Scenario: The remainder of a counter is a count whatever its loop ends at
    Given the word module "export function f(n) { const x = (BigInt(n >>> 0) * 0x9E3779B97F4A7C15n) ^ -77n; const size = n & 7 | 16; let r = 0; for (let i = 0; i < size; ++i) { const at = i % 8; r = (r * 31 + Number((x >> BigInt(at * 8)) & 0xFFn)) | 0; } return r; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ contains "std::uint64_t x = "
    And "f" of the word C++ gives -435568860 for 1 and -942702798 for -1

  Scenario: A word is turned around by taking one apart
    Given the word module "export function f(n) { let y = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n & 0xFFFFFFFFFFFFFFFFn; let z = 0n; for (let i = 0; i < 8; ++i) { z = (z << 8n) | (y & 0xFFn); y = y >> 8n; } const s = [z, z ^ (z >> 7n)]; return Number((s[0] ^ (s[1] >> 9n)) & 0xFFFFFFFFn) | 0; }"
    When the word module is translated to C++ with "--profile cpp/cpp20"
    Then the word C++ does not contain "PlyBigInt"
    And "f" of the word C++ gives -858115460 for 1 and 783272426 for -1
