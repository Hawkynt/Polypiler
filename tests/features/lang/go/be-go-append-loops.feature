@EndToEnd @Layer.go
Feature: Go backend: loops that append an array
  A loop that appends every element of an array, a list or a span is Go's one append of all of them (#3103, #4486),
  one over consecutive elements, also behind a place (#4492), the append of a range, and one that fills a new array with all of them a copy
  (#3378), also of a span up to its end (#4501) and in a private function every call gives a list nobody else holds (#4500); a loop without passes never touches the list. Any other loop over the indexes of one is a range (#3430).
  Lists that are joined into a new one are one expression, slices.Concat or append (#4335).
  The bytes a function makes of a word are appended by encoding/binary (#3453), also where several are joined (#4347).
  A part of an array that is only read is a slice of it, no copy (#4364), also while elements of another type are written (#4426).

  Scenario: Feeding bytes to an object is one append
    Given the JavaScript source "class C { constructor() { this.b = []; } feed(d) { for (let i = 0; i < d.length; i++) this.b.push(d[i]); } } export function f(n) { const c = new C(); const d = [n | 0, 7]; c.feed(d); c.feed(d); return c.b.length * 100 + c.b[2]; }"
    When it is translated to Go
    Then the package contains "*c.B = append(*c.B, d...)"
    And "f" of 5 is 405 and of 0 is 400

  Scenario: A span written to a stream is one append
    Given the C# source "using System; using System.IO; public static class S { static byte[] Written(ReadOnlySpan<byte> h, int n) { using var ms = new MemoryStream(); ms.Write(h); ms.WriteByte((byte)n); ms.Write(h.Slice(1)); return ms.ToArray(); } public static int F(int n) { var b = Written(new byte[] { 1, 2, 3 }, n); return b.Length * 100000 + b[0] * 10000 + b[2] * 1000 + b[3] * 100 + b[4] * 10 + b[5]; } }"
    When it is translated to Go
    Then the package contains "ms = append(ms, h...)"
    And the package does not contain "range h"
    And "F" of 5 is 613523 and of 0 is 613023

  Scenario: An empty span leaves the list alone, and the rest behind its first element is one append
    Given the C# source "using System; using System.Collections.Generic; public static class S { static void All(List<int> l, ReadOnlySpan<int> d) { for (int i = 0; i < d.Length; i++) l.Add(d[i]); } static void Rest(List<int> l, ReadOnlySpan<int> d) { for (int i = 1; i < d.Length; i++) l.Add(d[i]); } public static int F(int n) { var l = new List<int> { 7 }; var a = new int[n]; for (int i = 0; i < n; i++) a[i] = i + 4; All(l, a); Rest(l, a); return l.Count * 10 + l[l.Count - 1]; } }"
    When it is translated to Go
    Then the package contains "*l = append(*l, d...)"
    And the package contains "*l = append(*l, d[1:]...)"
    And "F" of 3 is 66 and of 0 is 17

  Scenario: A loop that starts behind the first element is one append of the rest
    Given the JavaScript source "export function g(n) { const d = [n | 0, 7, 8]; const l = []; for (let i = 1; i < d.length; i++) l.push(d[i]); return l.length * 100 + l[0]; }"
    When it is translated to Go
    Then the package contains "d[1:]...)"
    And "g" of 5 is 207 and of 0 is 207

  Scenario: A loop up to a limit of its own is one append of a range
    Given the JavaScript source "function part(d, n) { const l = []; for (let i = 0; i < n; i++) l.push(d[i]); return l; } export function p(n) { const d = new Uint8Array([4, 5, 6, 7]); const l = part(d, n | 0); d[3] = 9; return l.length * 100 + (l.length > 0 ? l[l.length - 1] : 0); }"
    When it is translated to Go
    Then the package contains "d[:n:len(d)]...)"
    And "p" of 3 is 306 and of 0 is 0

  Scenario: The literals behind a place are one append of a range
    Given the C# source "using System; using System.Collections.Generic; public static class S { public static int Take(byte[] d, int start, int n) { var o = new List<byte>(); for (int i = 0; i < n; i++) o.Add(d[start + i]); int r = 0; foreach (var x in o) r = r * 10 + x; return r; } public static int F(int n) { try { return Take(new byte[] { 1, 2, 3, 4, 5 }, 2, n); } catch (IndexOutOfRangeException) { return -1; } } }"
    When it is translated to Go
    Then the package contains "o = append(o, d[start:start+n:len(d)]...)"
    And "F" of 2 is 34 and of 0 is 0
    And "F" of 3 is 345 and of 4 is -1

  Scenario: The literals a private function appends to its caller's new list are one append of a range
    Given the C# source "using System; using System.Collections.Generic; public static class S { static void Run(List<byte> o, byte[] d, int start, int n) { for (int i = 0; i < n; i++) o.Add(d[start + i]); } static int Sum(byte[] d, int n) { var o = new List<byte>(); Run(o, d, 2, n); Run(o, d, 0, 1); int r = 0; foreach (var x in o) r = r * 10 + x; return r; } public static int F(int n) { try { return Sum(new byte[] { 1, 2, 3, 4, 5 }, n); } catch (IndexOutOfRangeException) { return -1; } } }"
    When it is translated to Go
    Then the package contains "*o = append(*o, d[start:start+n:len(d)]...)"
    And "F" of 2 is 341 and of 0 is 1
    And "F" of 3 is 3451 and of 4 is -1

  Scenario: The list a handler of the caller reads keeps the loop
    Given the C# source "using System; using System.Collections.Generic; public static class S { static void Run(List<byte> o, byte[] d, int start, int n) { for (int i = 0; i < n; i++) o.Add(d[start + i]); } public static int F(int n) { var o = new List<byte>(); try { Run(o, new byte[] { 1, 2, 3, 4, 5 }, 2, n); } catch (IndexOutOfRangeException) { o.Add(9); } int r = 0; foreach (var x in o) r = r * 10 + x; return r; } }"
    When it is translated to Go
    Then the package does not contain "...)"
    And "F" of 3 is 345 and of 4 is 3459

  Scenario: The second half of a state of JavaScript is one append of a range
    Given the JavaScript source "/** @param {uint8[]} s @returns {uint8[]} */ function half(s) { const t = []; for (let i = 0; i < 4; i++) t.push(s[4 + i]); return t; } export function h(n) { const s = new Uint8Array(8); for (let i = 0; i < 8; i++) s[i] = i + (n | 0); const t = half(s); return t.length * 100 + t[0] * 10 + t[3]; }"
    When it is translated to Go
    Then the package contains "t = append(t, s[4:8:len(s)]...)"
    And "h" of 0 is 447 and of 1 is 458

  Scenario: A copy out of the list itself stays a loop
    Given the C# source "using System.Collections.Generic; public static class S { public static int F(int n) { var o = new List<int> { 1, 2 }; int start = 1; for (int i = 0; i < n; i++) o.Add(o[start + i]); int s = 0; foreach (var x in o) s = s * 3 + x; return s; } }"
    When it is translated to Go
    Then the package does not contain "...)"
    And "F" of 2 is 53 and of 0 is 5

  Scenario: A copy of an array of bytes is Go's copy
    Given the JavaScript source "export function c(n) { const d = new Uint8Array([n | 0, 5, 6]); const k = new Uint8Array(d); d[0] = 9; return k.length * 100 + k[0]; }"
    When it is translated to Go
    Then the package contains "copy(k, d)"
    And "c" of 5 is 305 and of 0 is 300

  Scenario: A loop that leaves out elements stays
    Given the JavaScript source "export function o(n) { const d = [n | 0, 7, 8, 9]; const l = []; for (let i = 0; i < d.length; i += 2) l.push(d[i]); return l.length * 100 + l[1]; }"
    When it is translated to Go
    Then the package does not contain "...)"
    And "o" of 5 is 208 and of 0 is 208

  Scenario: No element leaves an absent list alone
    Given the JavaScript source "function add(l, d) { for (let i = 0; i < d.length; i++) l.push(d[i]); } export function h(n) { let l = null; const k = n | 0; if (k > 0) l = [1]; const d = []; for (let i = 0; i < k; i++) d.push(i); add(l, d); return d.length; }"
    When it is translated to Go
    Then the package contains "if len(*d) > 0 {"
    And "h" of 5 is 5 and of 0 is 0

  Scenario: A loop that reads the elements is a range over them
    Given the C# source "public static class S { public static int F(int n) { var d = new[] { n, 7, 9 }; var s = 0; for (var i = 0; i < d.Length; i++) s = s * 3 + d[i]; return s; } }"
    When it is translated to Go
    Then the package contains "for _, x := range d {"
    And "F" of 1 is 39 and of -2 is 12

  Scenario: A loop whose body changes the list stays a counted one
    Given the JavaScript source "export function g(n) { const l = [n | 0]; for (let i = 0; i < l.length; i++) if (l.length < 5) l.push(l[i] + 1); return l.length * 100 + l[4]; }"
    When it is translated to Go
    Then the package does not contain "range"
    And "g" of 1 is 505 and of 3 is 507

  Scenario: The bytes of a word are appended at once
    Given the JavaScript source "/** @param {uint32} w */ function u(w) { w = w >>> 0; return [w & 0xFF, (w >>> 8) & 0xFF, (w >>> 16) & 0xFF, (w >>> 24) & 0xFF]; } export function f(n) { const l = []; l.push(...u(((n | 0) + 258) >>> 0)); l.push(...u((n | 0) >>> 0)); return l.length * 1000 + l[0] * 10 + l[1]; }"
    When it is translated to Go
    Then the package contains "binary.LittleEndian.AppendUint32(l, "
    And "f" of 0 is 8021 and of 1 is 8031

  Scenario: Bytes in another order stay appended one by one
    Given the JavaScript source "/** @param {uint32} w */ function u(w) { w = w >>> 0; return [(w >>> 8) & 0xFF, w & 0xFF, (w >>> 24) & 0xFF, (w >>> 16) & 0xFF]; } export function f(n) { const l = []; l.push(...u(((n | 0) + 258) >>> 0)); return l.length * 1000 + l[0] * 10 + l[1]; }"
    When it is translated to Go
    Then the package does not contain "encoding/binary"
    And "f" of 0 is 4012 and of 1 is 4013

  Scenario Outline: Lists that are joined are one expression
    Given the JavaScript source "function join(a, b) { return a.concat(b); } export function f(n) { const l = []; for (let i = 0; i < (n | 0) + 4; i++) l.push((i * 3 + 1) & 255); const a = l.slice(0, n | 0), b = l.slice(2); const c = join(a, b); c.push(9); let s = c.length; for (let i = 0; i < c.length; i++) s = (s * 5 + c[i]) % 1000003; for (let i = 0; i < a.length; i++) s = (s * 5 + a[i]) % 1000003; return s; }"
    When it is translated to Go for "<profile>"
    Then the package contains "<text>"
    And the package does not contain "appendlist"
    And "f" of 0 is 609 and of 5 is 70706

    Examples:
      | profile | text                                                            |
      | go1.21  | append(append(make([]uint8, 0, len(*a)+len(*b)), *a...), *b...) |
      | go1.22  | slices.Concat(*a, *b)                                           |
      | go1.27  | slices.Concat(*a, *b)                                           |

  Scenario: Three lists are joined at once
    Given the JavaScript source "function join(a, b) { return a.concat(b, a); } export function f(n) { const l = []; for (let i = 0; i < (n | 0) + 4; i++) l.push((i * 3 + 1) & 255); const a = l.slice(0, n | 0), b = l.slice(2); const c = join(a, b); c.push(9); let s = c.length; for (let i = 0; i < c.length; i++) s = (s * 5 + c[i]) % 1000003; for (let i = 0; i < a.length; i++) s = (s * 5 + a[i]) % 1000003; return s; }"
    When it is translated to Go
    Then the package contains "slices.Concat(*a, *b, *a)"
    And "f" of 0 is 609 and of 5 is 124902

  Scenario: A list is copied before the next one is computed by a function that writes
    Given the JavaScript source "function next(a) { a[0] = (a[0] + 1) & 255; return a; } function join(a, b) { return a.concat(next(b)); } export function f(n) { const l = []; for (let i = 0; i < (n | 0) + 4; i++) l.push((i * 3 + 1) & 255); const a = l.slice(0, n | 0), b = l.slice(2); const c = join(a, b); c.push(9); let s = c.length; for (let i = 0; i < c.length; i++) s = (s * 5 + c[i]) % 1000003; for (let i = 0; i < a.length; i++) s = (s * 5 + a[i]) % 1000003; return s; }"
    When it is translated to Go
    Then the package contains "append(append([]uint8{}, *a...), *next(b)...)"
    And the package does not contain "slices.Concat"
    And "f" of 1 is 87871 and of 5 is 210599

  Scenario: A list that existed grows itself
    Given the JavaScript source "function join(a, b) { if (a.length > 0) a.push(...b); return a; } export function f(n) { const l = []; for (let i = 0; i < (n | 0) + 4; i++) l.push((i * 3 + 1) & 255); const a = l.slice(0, n | 0), b = l.slice(2); const c = join(a, b); c.push(9); let s = c.length; for (let i = 0; i < c.length; i++) s = (s * 5 + c[i]) % 1000003; for (let i = 0; i < a.length; i++) s = (s * 5 + a[i]) % 1000003; return s; }"
    When it is translated to Go
    Then the package does not contain "slices.Concat"
    And "f" of 0 is 79 and of 5 is 205199

  Scenario: The copy of a whole list is Go's own
    Given the JavaScript source "export function f(n) { const a = []; for (let i = 0; i < (n | 0); i++) a.push(i * 3 + 1); const b = a.slice(); b.push(9); b[0] = 7; let s = a.length; for (let i = 0; i < b.length; i++) s = s * 5 + b[i]; for (let i = 0; i < a.length; i++) s = s * 5 + a[i]; return s; }"
    When it is translated to Go
    Then the package contains "slices.Clone("
    And the package does not contain "2147483647"
    And "f" of 1 is 346 and of 4 is 11005895

  Scenario: The copy of a part of a list keeps its positions
    Given the JavaScript source "export function f(n) { const a = []; for (let i = 0; i < (n | 0); i++) a.push(i * 3 + 1); const b = a.slice(1); b.push(9); let s = a.length; for (let i = 0; i < b.length; i++) s = s * 5 + b[i]; return s; }"
    When it is translated to Go
    Then the package contains "2147483647"
    And "f" of 1 is 14 and of 4 is 3234

  Scenario Outline: The words of a block are appended to one slice
    Given the JavaScript source "function word(w) { return [(w >>> 24) & 255, (w >>> 16) & 255, (w >>> 8) & 255, w & 255]; } function block(a, b) { return [...word(a), ...word(b)]; } export function f(n) { const r = block((n | 0) * 70001 >>> 0, (n | 0) + 9 >>> 0); r.push(3); let s = r.length; for (let i = 0; i < r.length; i++) s = (s * 31 + r[i]) % 1000003; return s; }"
    When it is translated to Go for "<profile>"
    Then the package contains "<text>"
    And "f" of 0 is 578666 and of 5 is 165747

    Examples:
      | profile | text                           |
      | go1.18  | copy(r[len(a):], b)            |
      | go1.21  | binary.BigEndian.AppendUint32( |
      | go1.27  | binary.BigEndian.AppendUint32( |

  Scenario: A list in front of a word is appended in its turn
    Given the JavaScript source "function word(w) { return [(w >>> 24) & 255, (w >>> 16) & 255, (w >>> 8) & 255, w & 255]; } function salted(l, a) { return [...l, ...word(a), ...l]; } export function f(n) { const l = []; for (let i = 0; i < (n | 0); i++) l.push(i * 7 & 255); const r = salted(l, (n | 0) * 70001 >>> 0); r.push(3); let s = r.length; for (let i = 0; i < r.length; i++) s = (s * 31 + r[i]) % 1000003; return s; }"
    When it is translated to Go
    Then the package contains "+4)"
    And the package contains "binary.BigEndian.AppendUint32("
    And "f" of 0 is 145329 and of 5 is 428766

  Scenario: Words of a function that counts are computed in their order
    Given the JavaScript source "let k = 1; function word(w) { return [(w >>> 24) & 255, (w >>> 16) & 255, (w >>> 8) & 255, w & 255]; } function next() { k = (k * 75 + 74) % 65537; return k; } function block() { return [...word(next()), ...word(next()), ...word(next())]; } export function f(n) { k = n | 0; const r = block(); let s = r.length; for (let i = 0; i < r.length; i++) s = (s * 31 + r[i]) % 1000003; return s; }"
    When it is translated to Go
    Then "f" of 0 is 124027 and of 5 is 815779

  Scenario: Two lists are joined by a function that copies
    Given the JavaScript source "function join(a, b) { return [...a, ...b]; } export function f(n) { const l = []; for (let i = 0; i < (n | 0); i++) l.push(i * 7 & 255); const r = join(l, l); r.push(l.length); let s = r.length; for (let i = 0; i < r.length; i++) s = (s * 31 + r[i]) % 1000003; return s; }"
    When it is translated to Go
    Then the package does not contain "AppendUint32"
    And the package does not contain "plyCopy"
    And "f" of 0 is 31 and of 5 is 922463

  Scenario: A part of the input that is only read is no copy
    Given the JavaScript source "class C { constructor() { /** @type {uint8[]} */ this.b = []; } /** @param {uint8[]} d */ feed(d) { this.b.push(...d); } /** @param {uint8[]} x */ sum(x) { let s = 0; for (let i = 0; i < x.length; i++) s = s * 3 + x[i]; return s; } result() { let s = 0; for (let i = 0; i < this.b.length; i += 4) { const x = this.b.slice(i, i + 4); s = s * 7 + this.sum(x) + x[0]; } return s; } } export function f(n) { const c = new C(); c.feed([n | 0, 7, 8, 9, 5, 6]); return c.result(); }"
    When it is translated to Go
    Then the package contains "r = l[i:j:len(l)]"
    And the package does not contain "append(r"
    And "f" of 5 is 1678 and of 0 is 698

  Scenario: A part of the input that is an argument is no copy
    Given the JavaScript source "function sum(x) { let s = 0; for (let i = 0; i < x.length; i++) s = s * 3 + x[i]; return s; } export function f(n) { const d = [n | 0, 7, 8, 9]; return sum(d.slice(n | 0, 9)) * 100 + sum(d.slice(-2, 4)); }"
    When it is translated to Go
    Then the package contains "sum(d["
    And the package does not contain "append([]"
    And "f" of 1 is 9633 and of -3 is 9633

  Scenario: A part of an array that is written meanwhile is a copy
    Given the JavaScript source "export function f(n) { const d = [n | 0, 7, 8, 9]; const x = d.slice(n | 0, 4); d[1] = 50; return x.length * 100 + x[0]; }"
    When it is translated to Go
    Then the package contains "x := append([]int32{}, d["
    And the package does not contain "x := d["
    And "f" of 1 is 307 and of 0 is 400

  Scenario: A part of an array a method writes meanwhile is a copy
    Given the JavaScript source "class C { constructor(n) { this.b = [n | 0, 7, 8, 9]; } next() { this.b[1] += 5; return this.b[1]; } run(n) { const x = this.b.slice(n | 0, 3); const y = this.next(); return y * 100 + x[0]; } } export function f(n) { return new C(n | 0).run(n | 0); }"
    When it is translated to Go
    Then the package contains "x := append([]"
    And the package does not contain "x := (*c.B)["
    And "f" of 1 is 1207 and of 0 is 1200

  Scenario: A part of an array a method of another class writes meanwhile is a copy
    Given the JavaScript source "class A { constructor(b) { this.b = b; } step() { return 1; } } class B extends A { step() { this.b[0] = 40; return 2; } } export function f(n) { const d = [n | 0, 7, 8]; let a = new A(d); if ((n | 0) > 2) a = new B(d); const x = d.slice(0, (n | 0) + 1); const y = a.step(); return y * 100 + x[0]; }"
    When it is translated to Go
    Then the package contains "x := append([]"
    And the package does not contain "x := d["
    And "f" of 5 is 205 and of 1 is 101

  Scenario: A part that is written is a copy
    Given the JavaScript source "export function f(n) { const d = [n | 0, 7, 8, 9]; const x = d.slice(n | 0, 4); x[0] = 50; return d[1] * 100 + x[0] + d[0]; }"
    When it is translated to Go
    Then the package contains "x := append([]int32{}, d["
    And the package does not contain "x := d["
    And "f" of 1 is 751 and of 0 is 750

  Scenario: A part that is given back is a copy
    Given the JavaScript source "function head(d, n) { return d.slice(0, n); } export function f(n) { const d = [n | 0, 7, 8, 9]; const x = head(d, n | 0); d[0] = 60; return x.length * 100 + x[0]; }"
    When it is translated to Go
    Then the package contains "return append([]int32{}, d["
    And the package does not contain "return d["
    And "f" of 2 is 202 and of 1 is 101

  Scenario: A part of a part that is only read is no copy
    Given the JavaScript source "export function f(n) { const d = [n | 0, 7, 8, 9, 10, 11]; let s = 0; const x = d.slice(n | 0, 6); for (let i = 0; i < x.length; i += 2) { const y = x.slice(i, i + 2); s = s * 5 + y[0] * y.length; } return s; }"
    When it is translated to Go
    Then the package contains "y := x["
    And the package does not contain "append([]"
    And "f" of 1 is 451 and of 2 is 100

  Scenario: A part of the input is none beside words that are written
    Given the JavaScript source "class C { constructor(n) { /** @type {uint8[]} */ this.b = [n & 255, 7, 8, 9, 5, 6]; /** @type {uint32[]} */ this.w = [1, 2]; /** @type {uint8[]} */ this.o = this.b; } step(v) { this.w[0] = (this.w[0] ^ (v + 5)) >>> 0; } result() { let s = 0; for (let i = 0; i < this.b.length; i += 2) { const x = this.b.slice(i, i + 2); this.step(i); s = (s * 7 + x[0] * 3 + x[1]) & 65535; } return s + (this.w[0] & 255); } } export function f(n) { const c = new C(n | 0); return c.result(); }"
    When it is translated to Go
    Then the package contains "x := c.B["
    And the package does not contain "append([]"
    And "f" of 5 is 1340 and of 200 is 30005

  Scenario: A part of the input is a copy where its bytes are written by another name
    Given the JavaScript source "class C { constructor(n) { /** @type {uint8[]} */ this.b = [n & 255, 7, 8, 9, 5, 6]; /** @type {uint32[]} */ this.w = [1, 2]; /** @type {uint8[]} */ this.o = this.b; } step(v) { this.w[0] = (this.w[0] ^ (v + 5)) >>> 0; this.o[v] = 40; } result() { let s = 0; for (let i = 0; i < this.b.length; i += 2) { const x = this.b.slice(i, i + 2); this.step(i); s = (s * 7 + x[0] * 3 + x[1]) & 65535; } return s + (this.w[0] & 255); } } export function f(n) { const c = new C(n | 0); return c.result(); }"
    When it is translated to Go
    Then the package contains "x := append([]uint8{}, c.B["
    And the package does not contain "x := c.B["
    And "f" of 5 is 1340 and of 200 is 30005
