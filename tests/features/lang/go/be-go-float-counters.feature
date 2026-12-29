@EndToEnd @Layer.go
Feature: Go backend: counters of loops
  The part of O0030 that reads the conditions of loops (#3121): a JavaScript number a loop counts with is an
  integer in Go where the condition bounds it, whatever the step; so is a position the passes of a loop step (#3135).
  The test of an index in front of a read compares those integers (#3142).

  Scenario: A counter that steps by two through a string is an integer
    Given the JavaScript source "export function f(n) { const s = '0a1b2c'; let t = n | 0; for (let i = 0; i < s.length; i += 2) t = (t * 31 + parseInt(s.substr(i, 2), 16)) | 0; return t; }"
    When it is translated to Go
    Then the package does not contain "float64(0.0)"
    And the package does not contain "plyFloatToInt32Sat(i"
    And "f" of 0 is 10491 and of 1 is 40282

  Scenario: A counter of fractions stays a float
    Given the JavaScript source "export function g(n) { let t = n | 0; for (let x = 0; x < 2; x += 0.5) t = (t + x * 2) | 0; return t; }"
    When it is translated to Go
    Then the package contains "float64(0.0)"
    And "g" of 0 is 6 and of 5 is 11

  Scenario: A counter that passes the largest int32 ends the loop
    Given the JavaScript source "export function h(n) { const m = n | 0; let t = 0; for (let i = m - 3; i <= m; i += 2) t = (t + (i & 7)) | 0; return t; }"
    When it is translated to Go
    Then the package contains "int64"
    And "h" of 2147483647 is 10 and of 0 is 12

  Scenario: A position stepped in a loop another variable bounds is an integer
    Given the JavaScript source "export function p(n) { const a = [3, 1, 4, 1, 5, 9, 2, 6]; let t = n | 0; let pos = 0; for (let r = 0; r < 4; r++) { t = (t * 7 + a[pos]) | 0; pos++; t = (t * 7 + a[pos]) | 0; pos++; } return t; }"
    When it is translated to Go
    Then the package does not contain "pos float64"
    And "p" of 0 is 2660083 and of 1 is 8424884

  Scenario: A position by 16 in a loop a root bounds stays a float
    Given the JavaScript source "export function q(n) { const a = [3, 1, 4, 1]; const m = Math.sqrt(n | 0); let t = 0; let pos = 0; for (let r = 0; r < m; r++) { t = (t * 7 + a[(pos >> 4) & 3]) | 0; pos += 16; } return t; }"
    When it is translated to Go
    Then the package contains "pos float64"
    And "q" of 4 is 22 and of 1 is 3

  Scenario: A position stepped by one of two rates is an integer
    Given the JavaScript source "export function b(n) { n = n | 0; const d = new Uint8Array(100); for (let i = 0; i < 100; i++) d[i] = i * 7; let rate; if (n > 5) rate = 32; else rate = 16; let t = 0; let pos = 0; while (pos + rate <= d.length) { for (let i = 0; i < rate; i++) t = (t * 31 + d[pos + i]) | 0; pos += rate; } return (t + pos) | 0; }"
    When it is translated to Go
    Then the package does not contain "pos float64"
    And the package contains "int64(rate) <= int64(len(d))"
    And "b" of 1 is 1436655792 and of 9 is 1436655792

  Scenario: A position stepped by a number that may be negative stays a float
    Given the JavaScript source "export function c(n) { n = n | 0; const d = new Uint8Array(100); for (let i = 0; i < 100; i++) d[i] = i * 7; let t = 0; let pos = 0; let k = 0; while (pos + n <= d.length) { t = (t * 31 + pos) | 0; pos += n; k++; if (k > 9) break; } return (t + pos) | 0; }"
    When it is translated to Go
    Then the package contains "pos float64"
    And "c" of 16 is 15777936 and of -3 is -495089709

  Scenario: An index both arms check bounds the position behind them
    Given the JavaScript source "function pack(a, b) { return ((a << 8) | b) >>> 0; } export function e(n) { n = n | 0; const d = new Uint8Array(100); for (let i = 0; i < 100; i++) d[i] = i * 7; let t = 0; let pos = 0; while (pos + n <= d.length) { if (n === 8) t = (t * 31 + pack(d[pos], d[pos + 1])) | 0; else t = (t * 17 + pack(d[pos], d[pos + 1]) + pack(d[pos + 2], d[pos + 3])) | 0; pos += n; } return (t + pos) | 0; }"
    When it is translated to Go
    Then the package contains "pos int64"
    And the package does not contain "plyFloatToInt32Checked("
    And "e" of 8 is -1926042128 and of 16 is -2048459672

  Scenario: An index one arm checks bounds no position
    Given the JavaScript source "function pack(a, b) { return ((a << 8) | b) >>> 0; } export function h(n) { n = n | 0; const d = new Uint8Array(100); for (let i = 0; i < 100; i++) d[i] = i * 7; let t = 0; let pos = 0; while (pos + n <= d.length) { if (n === 8) t = (t * 31 + pack(d[pos], d[pos + 1])) | 0; else t = t + 1 | 0; pos += n; } return (t + pos) | 0; }"
    When it is translated to Go
    Then the package contains "pos float64"
    And "h" of 8 is -1926042128 and of 16 is 102

  Scenario: The test of an index in front of a read compares integers
    Given the JavaScript source "export function f(n) { const a = [3, 1, 4, 1, 5, 9, 2]; let t = n | 0; for (let i = 0; i < a.length; i += 2) t = (t * 7 + (a[i] | 0) + (a[i + 1] | 0) + (a[i - 1] | 0)) | 0; return t; }"
    When it is translated to Go
    Then the package does not contain "plyFloatToInt32Sat("
    And the package contains "a[i+1]"
    And "f" of 0 is 1782 and of 1 is 4183

  Scenario: The test of an index with a fraction stays a float's
    Given the JavaScript source "export function g(n) { const a = [3, 1, 4, 1]; let t = n | 0; for (let x = 0; x < 5; x += 0.5) t = (t * 3 + (a[x] | 0)) | 0; return t; }"
    When it is translated to Go
    Then the package contains "float64(int32(x)) == x"
    And "g" of 0 is 62235 and of 1 is 121284

  Scenario: The start a loop has tested is not clamped again
    Given the JavaScript source "export function h(n) { n = n | 0; const s = n > 0 ? '0aff' : '10'; const b = []; for (let i = 0; i < s.length; i += 2) b.push(parseInt(s.substr(i, 2), 16)); let t = 0; for (const x of b) t += x; return t | 0; }"
    When it is translated to Go
    Then the package contains "length := plyUTF16Len(s)"
    And the package does not contain "int64(plyUTF16Len(s))"
    And the package contains "plySubstring(s, int32(i), min(int32(2), length-int32(i)))"
    And "h" of 1 is 265 and of 0 is 16

  Scenario: A part whose positions are clamped is a slice expression
    Given the JavaScript source "export function p(n) { n = n | 0; const d = new Uint8Array(n); for (let i = 0; i < n; i++) d[i] = i + 1; const h = d.slice(0, 6), t = d.slice(-2), m = d.slice(3, 5); let r = h.length * 100 + t.length * 10 + m.length; for (const x of h) r = (r * 3 + x) | 0; for (const x of t) r = (r * 3 + x) | 0; for (const x of m) r = (r * 3 + x) | 0; return r; }"
    When it is translated to Go
    Then the package contains "d[:min(6, len(d))]"
    And the package contains "d[max(len(d)-2, 0):]"
    And the package contains "d[min(3, len(d)):min(5, len(d))]"
    And the package does not contain "plySlice"
    And "p" of 0 is 0 and of 1 is 994
    And "p" of 4 is 922336 and of 5 is 10289195
    And "p" of 6 is 36772667 and of 7 is 36772703

  Scenario: A part up to a position nothing is known of is a slice expression too
    Given the JavaScript source "export function q(n) { n = n | 0; const d = new Uint8Array([5, 6, 7, 8]); let r = 0; for (const x of d.slice(n, 3)) r = r * 10 + x; return r; }"
    When it is translated to Go
    Then the package contains "d[t:max("
    And "q" of 1 is 67 and of -2 is 7
    And "q" of 3 is 0 and of -9 is 567

  Scenario: A start nothing has tested is still clamped
    Given the JavaScript source "export function g(n) { n = n | 0; const s = n > 5 ? 'abcdef' : 'abc'; return s.substr(n, 2).length; }"
    When it is translated to Go
    Then the package contains "min("
    And "g" of 2 is 1 and of 9 is 0

  Scenario: The length of a string the loop writes is asked every time
    Given the JavaScript source "export function k(n) { let s = 'ab'; let c = 0; for (let i = 0; i < s.length; i++) { if (i < (n | 0)) s += 'x'; c++; } return c; }"
    When it is translated to Go
    Then the package does not contain "length :="
    And "k" of 0 is 2 and of 3 is 5

  Scenario: An index computed on 64 bits is Go's index
    Given the JavaScript source "/** @param {uint8[]} a @param {int32} i */ function g(a, i) { return a[i * 4 + 1]; } export function f(n) { return g(new Uint8Array([5, 6, 7, 8, 9, 10]), n | 0); }"
    When it is translated to Go
    Then the package does not contain "plyConvInt64ToInt32("
    And the package contains "[int64(i)*4+1]"
    And "f" of 0 is 6 and of 1 is 10

  Scenario: A whole number held on 64 bits is an index without a float
    Given the JavaScript source "function pack(a, b, c, d) { return ((d << 24) | (c << 16) | (b << 8) | a) >>> 0; } /** @param {uint8[]} b @param {int32} n */ function g(b, n) { let t = 0; for (let i = 0; i < n; i++) { const o = i * 4; t = (t ^ pack(b[o], b[o + 1], b[o + 2], b[o + 3])) >>> 0; t = (t + b[o]) >>> 0; } return t; } export function f(n) { return g(new Uint8Array([1, 2, 3, 4, 50, 60, 70, 80]), n | 0) % 65537; }"
    When it is translated to Go
    Then the package does not contain "plyFloatToInt32Checked("
    And the package contains "binary.LittleEndian.Uint32(b[o:])"
    And "f" of 1 is 65024 and of 2 is 59934

  Scenario: A parameter every caller gives whole numbers is an integer
    Given the JavaScript source "function word(b, off) { return ((b[off] << 24) | (b[off + 1] << 16) | (b[off + 2] << 8) | b[off + 3]) >>> 0; } /** @param {uint8[]} b @param {int32} n */ function g(b, n) { let t = 0; for (let i = 0; i < n; i++) { t = (t ^ word(b, i * 4)) >>> 0; t = (t + word(b, 4 + i)) >>> 0; } return t; } export function f(n) { return g(new Uint8Array([1, 2, 3, 4, 50, 60, 70, 80, 9]), n | 0) % 65537; }"
    When it is translated to Go
    Then the package does not contain "plyFloatToInt32Checked("
    And the package contains "off int64) uint32"
    And "f" of 0 is 0 and of 1 is 5654
    And "f" of 2 is 8645 and of 3 is 60790

  Scenario: A parameter one caller gives a fraction stays a float for that caller
    Given the JavaScript source "function at(b, off) { return b[off] | 0; } /** @param {int32} n */ export function f(n) { const b = new Uint8Array([10, 20, 30, 40, 50, 60]); let t = at(b, n / 2) * 100; for (let i = 0; i < 3; i++) t += at(b, i * 2); return t; }"
    When it is translated to Go
    Then the package contains "off float64)"
    And the package contains "off int64)"
    And "f" of 0 is 1090 and of 1 is 90
    And "f" of 2 is 2090 and of 3 is 90

  Scenario: A position stepped in every read, from a constant of the module on, is an integer
    Given the JavaScript source "const HALF = 9; const START = Math.floor(HALF / 4); /** @param {uint8[]} ek */ function g(ek) { let t = 0; let k = START; for (let r = 0; r < HALF / 3; r++) { t = (t * 3 + ek[k++]) | 0; t = (t * 5 + ek[k++]) | 0; } return t; } /** @param {int32} n */ export function f(n) { return g(new Uint8Array([1, 2, 3, 4, 50, 60, 70, n])); }"
    When it is translated to Go
    Then the package does not contain "float64(int32("
    And the package contains "ek[t2]"
    And "f" of 1 is 9276 and of 9 is 9284

  Scenario: A position that begins at a variable of the module something writes stays a float's
    Given the JavaScript source "let start = 2; /** @param {uint8[]} ek */ function g(ek) { let t = 0; let k = start; for (let r = 0; r < 2; r++) { t = (t * 3 + (ek[k++] | 0)) | 0; } return t; } /** @param {int32} n */ export function f(n) { if (n > 2) start = n / 2; else start = 2; return g(new Uint8Array([1, 2, 3, 4, 50, 60])); }"
    When it is translated to Go
    Then the package contains "float64(int32("
    And "f" of 0 is 13 and of 3 is 0

  Scenario: A counter stepped twice under its condition is an integer
    Given the JavaScript source "/** @param {uint8[]} b */ function g(b) { let t = 0; let n = 0; while (n <= 5) { t = (t * 3 + b[n++]) | 0; t = (t * 5 + b[n++]) | 0; } return t; } /** @param {int32} n */ export function f(n) { return g(new Uint8Array([1, 2, 3, 4, 50, n])); }"
    When it is translated to Go
    Then the package does not contain "float64(int32("
    And the package contains "for n <= 5 {"
    And "f" of 1 is 2111 and of 9 is 2119

  Scenario: The remainder of a position is Go's
    Given the JavaScript source "const SIZE = 5; /** @param {uint8[]} b @param {int32} n */ function g(b, n) { let t = 0; let p = 0; for (let i = 0; i < n; i++) { t = (t * 3 + b[(p + 1) % SIZE]) | 0; p = (p + 3) % SIZE; } return t; } /** @param {int32} n */ export function f(n) { return g(new Uint8Array([1, 2, 3, 4, 50]), n); }"
    When it is translated to Go
    Then the package does not contain "math.Mod(p"
    And the package contains "p = (p + 3) % sIZE"
    And "f" of 1 is 2 and of 7 is 13970

  Scenario: The remainder by a fraction stays a float's
    Given the JavaScript source "/** @param {uint8[]} b @param {int32} n */ function g(b, n) { let t = 0; for (let i = 0; i < n; i++) t = (t * 3 + (b[(i + 1) % 2.5] | 0)) | 0; return t; } /** @param {int32} n */ export function f(n) { return g(new Uint8Array([1, 2, 3, 4, 50]), n); }"
    When it is translated to Go
    Then the package contains "math.Mod("
    And "f" of 1 is 2 and of 5 is 244

  Scenario: A function that only returns whole numbers returns an integer
    Given the JavaScript source "const S = [7, 1, 250, 3]; function sbox(i) { return S[i & 3]; } /** @param {int32} n */ export function f(n) { let a = n >>> 0, b = 0; for (let r = 0; r < 3; r++) { b = sbox((a + r) >>> 0); b = (b << 8) >>> 0; a = (a ^ b) >>> 0; b = sbox((b >>> 8) >>> 0); a = (a + b) >>> 0; } return a % 65537; }"
    When it is translated to Go
    Then the package does not contain "float64(sbox"
    And the package does not contain "b = float64("
    And "f" of 0 is 1801 and of 1 is 264
    And "f" of 5 is 268 and of 1 is 264

  Scenario: A function that may return a fraction returns a float
    Given the JavaScript source "function half(i) { return i / 2; } /** @param {int32} n */ export function g(n) { let t = 0; for (let i = 0; i < 4; i++) t = (t * 3 + (half(i + n) >>> 0)) >>> 0; return t; }"
    When it is translated to Go
    Then the package contains ") float64 {"
    And "g" of 0 is 4 and of 1 is 14
    And "g" of 4 is 84 and of 0 is 4

  Scenario: A remainder a function returns is an index
    Given the JavaScript source "function mod(x) { return x % 8; } /** @param {uint8[]} k @param {int32} n */ function g(k, n) { let t = 0; for (let i = 0; i < n; i++) t = (t * 3 + k[mod((i & 15) + 5)]) | 0; return t; } /** @param {int32} n */ export function h(n) { return g(new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8]), n); }"
    When it is translated to Go
    Then the package contains "return x % 8"
    And the package does not contain "plyFloatToInt32Checked("
    And "h" of 1 is 6 and of 5 is 752

  Scenario: The block a hash fills is counted with integers
    Given the JavaScript source "class Absorber { /** @param {int32} size */ constructor(size) { if (!(size > 0)) throw new Error('size'); /** @type {int32} */ this._size = size; /** @type {uint8[]} */ this._held = new Uint8Array(size); this._pending = 0; /** @type {int32} */ this._sum = 0; } /** @param {uint8[]} data */ absorb(data) { const size = this._size, total = data.length; let offset = 0; while (offset < total) { if (this._pending === size) { this._sum = (this._sum * 31 + this._held[size - 1]) | 0; this._pending = 0; } const take = Math.min(size - this._pending, total - offset); for (let i = 0; i < take; i++) this._held[this._pending + i] = data[offset + i]; this._pending += take; offset += take; } } sum() { return (this._sum * 31 + this._pending) | 0; } } /** @param {int32} n */ export function f(n) { const data = new Uint8Array(n & 63); for (let i = 0; i < data.length; i++) data[i] = i * 7; const a = new Absorber(16); a.absorb(data); a.absorb(data); return a.sum(); }"
    When it is translated to Go
    Then the package contains "take := min(size-a.pending, total-offset)"
    And the package contains "= data[offset+i]"
    And the package does not contain "plyFloatToInt32Checked("
    And "f" of 5 is 10 and of 40 is 103486448

  Scenario: An index kept in a private field is an integer
    Given the JavaScript source "const SIZE = 5; class Ring { constructor() { /** @type {uint32[]} */ this._s = [7, 1, 9, 4, 3]; this._at = SIZE; } next() { if (this._at >= SIZE) this._at = 0; return this._s[this._at++]; } } /** @param {int32} n */ export function f(n) { const r = new Ring(); let t = 0; for (let i = 0; i < (n & 15); i++) t = (t * 3 + r.next()) | 0; return t; }"
    When it is translated to Go
    Then the package does not contain "float64"
    And "f" of 1 is 7 and of 12 is 1515262

  Scenario: A field that may hold a fraction stays a float
    Given the JavaScript source "class Half { constructor() { this._p = 8; } step() { this._p = this._p / 2; return this._p; } } /** @param {int32} n */ export function f(n) { const h = new Half(); let t = 0; for (let i = 0; i < (n & 7); i++) t += h.step() * 4; return t | 0; }"
    When it is translated to Go
    Then the package contains "p float64"
    And "f" of 2 is 24 and of 5 is 31
