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
