@EndToEnd @Layer.go
Feature: Go backend: loops that append an array
  A loop that appends every element of an array, a list or a span is Go's one append of all of them (#3103, #4486),
  one over consecutive elements, also behind a place (#4492), the append of a range, and one that fills a new array with all of them a copy
  (#3378); a loop without passes never touches the list. Any other loop over the indexes of one is a range (#3430).
  The bytes a function makes of a word are appended by encoding/binary (#3453).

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

  Scenario: An empty span leaves the list alone, and a loop behind its first element stays
    Given the C# source "using System; using System.Collections.Generic; public static class S { static void All(List<int> l, ReadOnlySpan<int> d) { for (int i = 0; i < d.Length; i++) l.Add(d[i]); } static void Rest(List<int> l, ReadOnlySpan<int> d) { for (int i = 1; i < d.Length; i++) l.Add(d[i]); } public static int F(int n) { var l = new List<int> { 7 }; var a = new int[n]; for (int i = 0; i < n; i++) a[i] = i + 4; All(l, a); Rest(l, a); return l.Count * 10 + l[l.Count - 1]; } }"
    When it is translated to Go
    Then the package contains "*l = append(*l, d...)"
    And the package contains "*l = append(*l, d[i])"
    And "F" of 3 is 66 and of 0 is 17

  Scenario: A loop that starts behind the first element is one append of the rest
    Given the JavaScript source "export function g(n) { const d = [n | 0, 7, 8]; const l = []; for (let i = 1; i < d.length; i++) l.push(d[i]); return l.length * 100 + l[0]; }"
    When it is translated to Go
    Then the package contains "d[1:]...)"
    And "g" of 5 is 207 and of 0 is 207

  Scenario: A loop up to a limit of its own is one append of a range
    Given the JavaScript source "function part(d, n) { const l = []; for (let i = 0; i < n; i++) l.push(d[i]); return l; } export function p(n) { const d = new Uint8Array([4, 5, 6, 7]); const l = part(d, n | 0); return l.length * 100 + (l.length > 0 ? l[l.length - 1] : 0); }"
    When it is translated to Go
    Then the package contains "d[:n:len(d)]...)"
    And "p" of 3 is 306 and of 0 is 0

  Scenario: The literals behind a place are one append of a range
    Given the C# source "using System; using System.Collections.Generic; public static class S { public static int Take(byte[] d, int start, int n) { var o = new List<byte>(); for (int i = 0; i < n; i++) o.Add(d[start + i]); int r = 0; foreach (var x in o) r = r * 10 + x; return r; } public static int F(int n) { try { return Take(new byte[] { 1, 2, 3, 4, 5 }, 2, n); } catch (IndexOutOfRangeException) { return -1; } } }"
    When it is translated to Go
    Then the package contains "o = append(o, d[start:start+n:len(d)]...)"
    And "F" of 2 is 34 and of 0 is 0
    And "F" of 3 is 345 and of 4 is -1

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
