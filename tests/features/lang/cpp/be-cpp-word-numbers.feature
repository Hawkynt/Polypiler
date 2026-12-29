@EndToEnd @Layer.native
Feature: C++ holds numbers only words are read of in words
  The part of O0030 for numbers of JavaScript nothing but words is read of, or nothing but words written to (#4264): they
  are 32-bit integers in C++, in arrays and lists and through the calls of the module as well. The values are node's.

  Scenario Outline: The numbers of an array two functions share are words
    Given the whole-number module "export function mix(r, k) { r[0] = (r[0] ^ k ^ (r[2] & r[3])) | 0; r[1] = (r[1] ^ (r[0] << 3)) >>> 0; } export function f(n) { const r = [n | 0, n >>> 16, 3000000000, -7]; for (let i = 0; i < 4; i++) mix(r, i); return r[0] ^ (r[1] << 8) ^ r[2]; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "static void mix_words(std::array<std::uint32_t, 4>& r, std::int32_t k) {"
    And the whole-number C++ contains "void mix(std::vector<double>& r, std::int32_t k) {"
    And "f" of the whole-number C++ gives -1294971387 for 5 and 1305497343 for -1
    And "f" of the whole-number C++ gives 1305566864 for -70000 and -850374913 for 2147483647

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An array one element of which is read as a fraction stays an array of doubles
    Given the whole-number module "export function mix(r, k) { r[0] = (r[0] ^ k ^ (r[2] & r[3])) | 0; r[1] = r[0] / 2; } export function f(n) { const r = [n | 0, 0, 3000000000, -7]; for (let i = 0; i < 3; i++) mix(r, i); return (r[1] * 10) | 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::array<double, 4> r"
    And the whole-number C++ does not contain "mix_words"
    And "f" of the whole-number C++ gives 2115098142 for 5 and -2115098132 for -1
    And "f" of the whole-number C++ gives -2115407137 for -70000 and 32385516 for 2147483647

  Scenario: A fraction only words are read of is converted once
    Given the whole-number module "export function f(n) { const m = n | 0; let s = m * 4294967296.5; let t = 0; for (let i = 0; i < 3; i++) t = (t + (s ^ i) + (s >>> 4)) | 0; return t; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::uint32_t s = static_cast<std::uint32_t>(ply_to_int32(static_cast<double>(m) * 4294967296.5));"
    And "f" of the whole-number C++ gives 5 for 5 and 3 for -1
    And "f" of the whole-number C++ gives 805194807 for -70000 and -872415229 for 2147483647

  Scenario: A parameter of an exported function is converted where the function begins
    Given the whole-number module "/** @param {number} x */ export function f(x) { let z = 0; for (let i = 0; i < 9; i++) { if (i & 1) z ^= x; x = (x << 1) ^ (x & 128 ? 195 : 0); } return z & 65535; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "f(double x) {"
    And the whole-number C++ contains "std::int32_t x_2 = ply_to_int32(x);"
    And "f" of the whole-number C++ gives 839 for 5 and 14340 for -1
    And "f" of the whole-number C++ gives 4961 for -70000 and 14340 for 2147483647

  Scenario: The numbers of a list that grows are words
    Given the whole-number module "export function f(n) { const m = n | 0; const w = []; for (let i = 0; i < 6; i++) w.push(i % 2 === 0 ? (m * i) | 0 : (m ^ i) >>> 0); let t = 0; for (let i = 0; i < 6; i++) t = ((t ^ (w[i] >>> 3)) + (w[i] & 255)) | 0; return t; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::vector<std::uint32_t> w"
    And the whole-number C++ does not contain "double"
    And "f" of the whole-number C++ gives 43 for 5 and -1610612487 for -1
    And "f" of the whole-number C++ gives 536810151 for -70000 and 1342177529 for 2147483647

  Scenario Outline: The number of a field only its class names is a word
    Given the whole-number module "class Gen { constructor(seed) { this._state = 0; this._state = (seed ^ 99) | 0; } next() { this._state = (this._state ^ (this._state << 13)) >>> 0; this._state = (this._state ^ (this._state >>> 17)) | 0; return (this._state ^ (this._state << 5)) | 0; } } export function f(n) { const g = new Gen(n | 0); let t = 0; for (let i = 0; i < 5; i++) t = (t ^ g.next()) | 0; return t; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "this->state ^= this->state << 13;"
    And the whole-number C++ does not contain "double"
    And "f" of the whole-number C++ gives 572805220 for 5 and -1739552299 for -1
    And "f" of the whole-number C++ gives 1349561083 for -70000 and 147377489 for 2147483647

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The numbers of an array in a field only its class names are words
    Given the whole-number module "class Gen { constructor(seed) { this._r = [seed | 0, seed >>> 0, 3000000000, -7]; } next(k) { const r = this._r; r[0] = (r[0] ^ (r[1] << 13) ^ k) >>> 0; r[1] = (r[2] ^ (r[0] >>> 17)) | 0; r[3] = (r[3] ^ r[1]) | 0; return (r[0] ^ r[3]) | 0; } } export function f(n) { const g = new Gen(n | 0); let t = 0; for (let i = 0; i < 5; i++) t = (t ^ g.next(i)) | 0; return t; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::shared_ptr<std::vector<std::uint32_t>> r = this->r;"
    And "f" of the whole-number C++ gives 1294229924 for 5 and 1294261854 for -1
    And "f" of the whole-number C++ gives 1862942262 for -70000 and -852746722 for 2147483647

  Scenario: A field others may name stays a double
    Given the whole-number module "class Gen { constructor(seed) { this.state = 0; this.state = (seed ^ 99) | 0; } next() { this.state = (this.state ^ (this.state << 13)) >>> 0; this.state = (this.state ^ (this.state >>> 17)) | 0; return (this.state ^ (this.state << 5)) | 0; } } export function f(n) { const g = new Gen(n | 0); let t = 0; for (let i = 0; i < 5; i++) t = (t ^ g.next()) | 0; return t; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "this->state = static_cast<double>("
    And "f" of the whole-number C++ gives 572805220 for 5 and -1739552299 for -1
    And "f" of the whole-number C++ gives 1349561083 for -70000 and 147377489 for 2147483647

  Scenario: The pass is switched off
    Given the whole-number module "export function mix(r, k) { r[0] = (r[0] ^ k ^ (r[2] & r[3])) | 0; r[1] = (r[1] ^ (r[0] << 3)) >>> 0; } export function f(n) { const r = [n | 0, n >>> 16, 3000000000, -7]; for (let i = 0; i < 4; i++) mix(r, i); return r[0] ^ (r[1] << 8) ^ r[2]; }"
    When the whole-number module is translated to C++ with "--disable-opt O0030"
    Then the whole-number C++ does not contain "mix_words"
    And "f" of the whole-number C++ gives -1294971387 for 5 and 1305497343 for -1
    And "f" of the whole-number C++ gives 1305566864 for -70000 and -850374913 for 2147483647
