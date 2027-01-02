@EndToEnd @Layer.go
Feature: Go backend: strings and arrays that may be null
  A place of a string that may be null is a pointer to a string, and a null array the nil slice, whose
  length is taken only behind a test. An array of strings with null in it holds pointers. A pointer
  to a value is made by new from go1.26. The values are .NET's, of the C# compiler's build of the same source, and node's.

  Scenario Outline: Null arrays give what .NET gives
    Given the C# classes with arrays that may be null
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: Null strings give what node gives
    Given the JavaScript classes with strings that may be null
    When they are translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A tested array is measured without a check
    Given the C# source "public static class S { public static int F(byte[] d) { if (d == null || d.Length == 0) return -1; return d.Length; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "if len(d) == 0 {"
    And the package contains "return int32(len(d))"

  Scenario Outline: A table of strings with free places gives what node gives
    Given the JavaScript table of strings with free places
    When it is translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: An array of strings without null stays one
    Given the JavaScript source "export function f(n) { const a = new Array(3); a[n | 0] = 'x'; return a[0] + a[1].length; }"
    When it is translated to Go for "go1.27"
    Then the package contains "make([]string, 3)"
    And the package does not contain "*string"

  Scenario: The text of a string that may be null is a string
    Given the JavaScript source "function g(name, n) { if (n > 5) throw new Error(`no ${name} of ${n}`); return n; } /** @param {string} s */ export function f(s) { return g(s.length > 7 ? null : s, s.length); }"
    When it is translated to Go for "go1.27"
    Then the package contains "t = "null""
    And the package does not contain "{"null"}"
    And f of "abcdef" fails with "no abcdef of 6"
    And f of "abcdefgh" fails with "no null of 8"
    And f of "ab" gives 2

  Scenario: An array one of two branches has shown is checked behind both
    Given the C# source "public static class S { public static int F(byte[] d, int n) { if (d == null) n = 1; if (n > 1) n = d.Length; return d.Length + n; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "len(plyNotNilUint8s(d))"

  Scenario Outline: A pointer to a value is made the way the version has
    Given the JavaScript source "class C { constructor() { this.year = null; this.name = null; } } /** @param {string} s */ export function f(s) { const c = new C(); c.year = 2001; if (s.length > 1) c.name = s; return (c.year === null ? 0 : c.year) + (c.name === null ? 0 : c.name.length); }"
    When it is translated to Go for "<profile>"
    Then the package contains "<form>"
    And the package does not contain "<other>"
    And f of "abc" gives 2004
    And f of "a" gives 2001

    Examples:
      | profile | form            | other           |
      | go1.25  | &[]int32{2001}  | new(            |
      | go1.26  | new(int32(2001) | &[]int32{       |
      | go1.27  | new(int32(2001) | &[]int32{       |

  Scenario: A value tested for null is held in a variable declared with it
    Given the JavaScript source "class A { constructor(n) { this.name = n; } } function g(a) { if (a === null) throw new Error('none'); if (!a.name) return 0; return a.name.length; } /** @param {string} s */ export function f(s) { return g(new A(s.length > 3 ? null : s)); }"
    When it is translated to Go for "go1.27"
    Then the package contains "t0 := a.Name"
    And the package does not contain "var t0"
    And f of "abc" gives 3
    And f of "abcd" gives 0

  Scenario: A choice in a choice sets the variable itself
    Given the JavaScript source "/** @param {string} s */ export function f(s) { const n = s.length > 3 ? 'long' : s.length > 2 ? s : s + '!'; return n + n.length; }"
    When it is translated to Go for "go1.27"
    Then the package contains "} else if "
    And the package does not contain "n = t"
    And f of "abcd" gives "long4"
    And f of "abc" gives "abc3"
    And f of "ab" gives "ab!3"

  Scenario: A variable one arm uses alone is declared there
    Given the JavaScript source "class A { constructor(n) { this.name = n; } } function g(a, k) { if (k > 2) { if (!a.name) return 0; return a.name.length + k; } return k; } /** @param {string} s */ export function f(s) { return g(new A(s.length > 3 ? null : s), s.length); }"
    When it is translated to Go for "go1.27"
    Then the package contains "t0 := a.Name"
    And the package does not contain "var t0"
    And f of "ab" gives 2
    And f of "abc" gives 6
    And f of "abcd" gives 0

  Scenario: What follows an arm that leaves is outdented, declarations too
    Given the JavaScript source "/** @param {string} s */ export function f(s) { if (s.length > 3) { return 'long'; } else { const n = s + s; return n + n.length; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "n := s + s"
    And the package does not contain "} else {"
    And f of "abcd" gives "long"
    And f of "ab" gives "abab4"
    And f of "a" gives "aa2"

  Scenario: A choice between a value and what it equals is the value
    Given the JavaScript source "class A { constructor(n) { this.name = n; } } function g(a) { const n = a.name || ''; return n + n.length; } /** @param {string} s */ export function f(s) { return g(new A(s)); }"
    When it is translated to Go for "go1.27"
    Then the package contains "n := a.Name"
    And the package does not contain "} else {"
    And f of "ab" gives "ab2"
    And f of "" gives "0"

  Scenario: Two arms in a row that do the same are one
    Given the JavaScript source "/** @param {string} s */ export function f(s) { let r = 0; if (s.length > 5) { r = s.length * 3; } else if (s === 'ab') { r = s.length * 3; } else { r = 1; } return r; }"
    When it is translated to Go for "go1.27"
    Then the package contains " || s == "ab" {"
    And the package does not contain "} else if "
    And f of "abcdef" gives 18
    And f of "ab" gives 6
    And f of "abc" gives 1

  Scenario: A variable whose value has its type is declared without it
    Given the JavaScript source "/** @param {string} s */ export function f(s) { let t = 'a'; if (s.length > 2) t = s; return t + t.length; }"
    When it is translated to Go for "go1.27"
    Then the package contains "t := "a""
    And the package does not contain "string = "
    And f of "abc" gives "abc3"
    And f of "ab" gives "a1"

  Scenario: The rows of a table do not name their type
    Given the JavaScript source "const ROWS = [[1, 2, 3], [4, 5, 6]]; /** @param {string} s */ export function f(s) { return ROWS[s.length][1] * 10 + ROWS[1][s.length]; }"
    When it is translated to Go for "go1.27"
    Then the package contains "{1, 2, 3},"
    And the package contains "{4, 5, 6},"
    And f of "" gives 24
    And f of "a" gives 55

  Scenario: A row alone does not get a line of its own
    Given the JavaScript source "const ROWS = [[1, 2, 3]]; /** @param {string} s */ export function f(s) { return ROWS[0][s.length] * 10 + ROWS.length; }"
    When it is translated to Go for "go1.27"
    Then the package contains "{{1, 2, 3}}"
    And f of "ab" gives 31

  Scenario: An object in a list leaves out its type, a field names it
    Given the JavaScript source "class Size { constructor(min, max) { this.min = min; this.max = max; } } class A { constructor(k) { this.sizes = [new Size(k, 2), new Size(3, k + 4)]; } } /** @param {string} s */ export function f(s) { const a = new A(s.length); return a.sizes[0].min * 100 + a.sizes[1].min * 10 + a.sizes[1].max; }"
    When it is translated to Go for "go1.27"
    Then the package does not contain "&Size{Min"
    And f of "ab" gives 236

  Scenario: An element is appended to the list itself
    Given the JavaScript source "const all = []; class A { constructor() { this.held = []; } } function put(a, n) { all.push(n); a.held.push(n + 1); return all.length * 10 + a.held.length; } /** @param {string} s */ export function f(s) { const a = new A(); put(a, s.length); return put(a, 1); }"
    When it is translated to Go for "go1.27"
    Then the package does not contain "t0"
    And f of "ab" gives 22

  Scenario: A value read in front of a step is read from the variable itself
    Given the JavaScript source "/** @param {string} s */ export function f(s) { let k = s.length; const r = k++ * 10; const q = k-- * 3; return r + q + k; }"
    When it is translated to Go for "go1.27"
    Then the package contains "k++"
    And the package contains "k--"
    And the package does not contain "t := "
    And f of "ab" gives 31
    And f of "" gives 3

  Scenario: A value the statement reads behind the step as well waits in a variable
    Given the JavaScript source "/** @param {string} s */ export function f(s) { let k = s.length; const r = k++ * 10 + k; return r; }"
    When it is translated to Go for "go1.27"
    Then the package contains ":= k"
    And f of "ab" gives 23

  Scenario: A negation goes inside its condition
    Given the JavaScript source "/** @param {string} s */ export function f(s) { return !(s !== 'ab' && s !== 'c') ? 1 : 2; }"
    When it is translated to Go for "go1.27"
    Then the package contains "s == "ab" || s == "c""
    And the package does not contain "!("
    And f of "ab" gives 1
    And f of "c" gives 1
    And f of "a" gives 2

  Scenario: A test around nothing is not written
    Given the JavaScript source "class A { constructor(n) { this.name = n; } } class B extends A { } function g(a) { if (a instanceof B) { } return a.name.length; } /** @param {string} s */ export function f(s) { return g(new A(s)) + g(new B(s)); }"
    When it is translated to Go for "go1.27"
    Then the package does not contain "nil"
    And f of "ab" gives 4

  Scenario Outline: A small array a function gives back is a value
    Given the JavaScript source "function mix(s) { return new Uint32Array([s[1], s[0] + s[1]]); } /** @param {string} s */ export function f(s) { let a = new Uint32Array([s.length * 3, 1]); for (let i = 0; i < 5; i++) { a = mix(a); a[1] ^= i; } return a[0] * 100 + a[1]; }"
    When it is translated to Go for "<profile>"
    Then the package contains ") [2]uint32 {"
    And the package contains "a = mix(a[:])"
    And the package does not contain "[]uint32{"
    And f of "ab" gives 2446
    And f of "" gives 1020

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A small array two names share stays a slice
    Given the JavaScript source "function pair(n) { return new Uint32Array([n, n + 1]); } /** @param {string} s */ export function f(s) { const a = pair(s.length); const b = a; b[0] = 7; return a[0] + b[1]; }"
    When it is translated to Go for "go1.27"
    Then the package does not contain "[2]uint32"
    And f of "ab" gives 10

  Scenario Outline: Strings that may be null are joined
    Given the C# functions that join strings that may be null
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A string that may be null as an element of a list is refused
    Given a function that puts a string it has tested for null into a list
    When it is checked for Go
    Then it is refused with "PLY2151"

  Scenario Outline: The computed message of an exception is the text of the panic
    Given the JavaScript source "/** @param {string} s */ export function f(s) { if (s.length > 1) throw new Error('no ' + s); return s.length; }"
    When it is translated to Go for "<profile>"
    Then f of "ab" fails with "no ab"
    And f of "a" gives 1

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |
