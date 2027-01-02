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
    Then the whole-number C++ contains "auto& r = this->r;"
    And "f" of the whole-number C++ gives 1294229924 for 5 and 1294261854 for -1
    And "f" of the whole-number C++ gives 1862942262 for -70000 and -852746722 for 2147483647

  Scenario: A field others may name stays a double
    Given the whole-number module "class Gen { constructor(seed) { this.state = 0; this.state = (seed ^ 99) | 0; } next() { this.state = (this.state ^ (this.state << 13)) >>> 0; this.state = (this.state ^ (this.state >>> 17)) | 0; return (this.state ^ (this.state << 5)) | 0; } } export function f(n) { const g = new Gen(n | 0); let t = 0; for (let i = 0; i < 5; i++) t = (t ^ g.next()) | 0; return t; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "this->state = static_cast<double>("
    And "f" of the whole-number C++ gives 572805220 for 5 and -1739552299 for -1
    And "f" of the whole-number C++ gives 1349561083 for -70000 and 147377489 for 2147483647

  Scenario Outline: A state of words stays one where copies of it are kept as numbers
    Given the whole-number module "/** @param {number[]} s @param {int32} k */ function mix(s, k) { for (let i = 0; i < 4; i++) s[i] = (s[i] ^ (s[(i + 1) & 3] << 3) ^ k) >>> 0; } export function f(n) { const kept = []; const s = new Array(4); s.fill(0); s[1] = n >>> 0; for (let r = 0; r < 3; r++) { mix(s, r); kept.push([...s]); } kept.push([n / 4]); return (kept[0][1] / 2 + kept[2][0] / 4 + kept[1][3]) | 0; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "std::array<std::uint32_t, 4> s{};"
    And the whole-number C++ contains "kept.push_back(std::vector<double>(s.begin(), s.end()));"
    And "f" of the whole-number C++ gives 340 for 5 and -1073741883 for -1
    And "f" of the whole-number C++ gives -1078396813 for -70000 and 2147483589 for 2147483647

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A copy only words are read of holds words, whatever a caller gives
    Given the whole-number module "/** @param {number[]} a @param {int32} k */ export function g(a, k) { const s = [...a]; for (let r = 0; r < 5; r++) for (let i = 0; i < 4; i++) s[i] = (s[i] ^ (s[(i + r) & 3] >>> 3) ^ k) | 0; return s[0] ^ s[1] ^ s[2] ^ s[3]; } export function f(n) { return g([n, n / 2, NaN, n * 4294967296.5], 7); }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "g(const std::vector<double>& a, std::int32_t k) {"
    And the whole-number C++ contains "std::vector<std::int32_t> s = converted0(a);"
    And "f" of the whole-number C++ gives 5 for 5 and -477103904 for -1
    And "f" of the whole-number C++ gives -478070934 for -70000 and 29564407 for 2147483647

  Scenario: A copy that is read as a fraction stays one of doubles
    Given the whole-number module "export function f(n) { const a = [n | 0, 7]; const s = [...a]; for (let r = 0; r < 5; r++) s[1] = (s[1] ^ (s[0] << r)) / 2; return (s[1] * 8 + a[0]) | 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::vector<double> s"
    And the whole-number C++ does not contain "converted"
    And "f" of the whole-number C++ gives 261 for 5 and -53 for -1
    And "f" of the whole-number C++ gives -5336828 for -70000 and -1610612789 for 2147483647

  Scenario: Words that are appended to a list of doubles are one insert
    Given the whole-number module "export function f(n) { const out = []; const s = [n >>> 0, 5, 9]; for (let r = 0; r < 3; r++) { s[r] = (s[r] ^ (s[(r + 1) % 3] << 1)) >>> 0; for (let i = 0; i < s.length; i++) out.push(s[i]); } out.push(0.5); let t = 0; for (let i = 0; i < out.length; i++) t = t / 2 + out[i]; return t | 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::array<std::uint32_t, 3> s"
    And the whole-number C++ contains "out.insert(out.end(), s.begin(), s.end());"
    And the whole-number C++ does not contain "converted"
    And "f" of the whole-number C++ gives 21 for 5 and -1535115273 for -1
    And "f" of the whole-number C++ gives -1535195221 for -70000 and -1841299465 for 2147483647

  Scenario Outline: The numbers of a table that is made when the module is loaded are integers
    Given the whole-number module "function hex(s) { const r = []; for (let i = 0; i < s.length; i += 2) r.push(parseInt(s.substr(i, 2), 16)); return r; } const S = hex('0C0A0D030E0B0F07'); const V = [5, 0, 7, 2, 1, 4, 6, 3]; function sub(s, other) { const t = other ? V : S; for (let i = 0; i < 4; i++) s[i] = t[s[i] & 7]; } export function f(n) { const s = [n & 7, (n >>> 3) & 7, (n >>> 6) & 7, n >>> 29]; for (let r = 0; r < 5; r++) { sub(s, (r & 1) === 1); s[r & 3] = s[r & 3] ^ S[r]; } return (s[0] << 12) | (s[1] << 8) | (s[2] << 4) | s[3]; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "constexpr std::array<std::int32_t, 8> ply_g_s = {12, 10, 13, 3, 14, 11, 15, 7};"
    And the whole-number C++ does not contain "double"
    And "f" of the whole-number C++ gives 15678 for 5 and 2042 for -1
    And "f" of the whole-number C++ gives 13274 for -70000 and 2039 for 2147483647

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The numbers of a table a function fills are integers
    Given the whole-number module "const P = []; function fill() { for (let i = 0; i < 8; i++) P.push((i * 5 + 3) % 8); } export function f(n) { if (P.length === 0) fill(); let t = 0; for (let i = 0; i < 8; i++) t = (t << 3) ^ (((n >>> i) & 1) << P[i]); return t | 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::vector<std::int32_t> ply_g_p = {};"
    And the whole-number C++ does not contain "shared_ptr"
    And "f" of the whole-number C++ gives 17825792 for 5 and 18170960 for -1
    And "f" of the whole-number C++ gives 65600 for -70000 and 18170960 for 2147483647

  Scenario: A table that is read as a fraction stays one of doubles
    Given the whole-number module "const S = [0.5, 1, 2.25, 4]; export function f(n) { let t = 0; for (let i = 0; i < 4; i++) t = t + (n & 255) * S[(i + n) & 3]; return t | 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "constexpr std::array<double, 4> ply_c_s"
    And "f" of the whole-number C++ gives 38 for 5 and 1976 for -1
    And "f" of the whole-number C++ gives 1116 for -70000 and 1976 for 2147483647

  Scenario Outline: The numbers of round keys in a list of lists are words
    Given the whole-number module "/** @param {number[]} k @param {int32} r */ function next(k, r) { const o = new Array(4); for (let i = 0; i < 4; i++) o[i] = (k[i] ^ (k[(i + 1) & 3] << 3) ^ r) >>> 0; return o; } export function f(n) { const keys = [[n >>> 0, 5, 9, 3000000000]]; for (let r = 0; r < 4; r++) keys.push(next(keys[r], r)); let t = 0; for (let r = 4; r >= 0; r--) { const k = keys[r]; for (let i = 0; i < 4; i++) t = (t << 1) ^ k[i] ^ (k[i] >>> 7); } return t; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "std::vector<std::shared_ptr<std::vector<std::uint32_t>>> keys"
    And the whole-number C++ does not contain "double"
    And "f" of the whole-number C++ gives 457786418 for 5 and -206158230 for -1
    And "f" of the whole-number C++ gives 996924002 for -70000 and 2075543146 for 2147483647

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A list of lists with a fraction in one of them stays one of doubles
    Given the whole-number module "/** @param {number[]} k @param {int32} r */ function next(k, r) { const o = new Array(4); for (let i = 0; i < 4; i++) o[i] = (k[i] ^ (k[(i + 1) & 3] << 3) ^ r) >>> 0; return o; } export function f(n) { const keys = [[n >>> 0, 5, 9, 0.5]]; for (let r = 0; r < 4; r++) keys.push(next(keys[r], r)); let t = 0; for (let r = 4; r >= 0; r--) { const k = keys[r]; for (let i = 0; i < 4; i++) t = t / 2 + k[i]; } return t | 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::vector<std::shared_ptr<std::vector<double>>> keys"
    And "f" of the whole-number C++ gives 15 for 5 and 851312646 for -1
    And "f" of the whole-number C++ gives 851257241 for -70000 and 564989958 for 2147483647

  Scenario: The pass is switched off
    Given the whole-number module "export function mix(r, k) { r[0] = (r[0] ^ k ^ (r[2] & r[3])) | 0; r[1] = (r[1] ^ (r[0] << 3)) >>> 0; } export function f(n) { const r = [n | 0, n >>> 16, 3000000000, -7]; for (let i = 0; i < 4; i++) mix(r, i); return r[0] ^ (r[1] << 8) ^ r[2]; }"
    When the whole-number module is translated to C++ with "--disable-opt O0030"
    Then the whole-number C++ does not contain "mix_words"
    And "f" of the whole-number C++ gives -1294971387 for 5 and 1305497343 for -1
    And "f" of the whole-number C++ gives 1305566864 for -70000 and -850374913 for 2147483647
