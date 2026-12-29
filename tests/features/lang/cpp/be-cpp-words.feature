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
    Then the word C++ contains "std::vector<std::uint64_t> words"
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
