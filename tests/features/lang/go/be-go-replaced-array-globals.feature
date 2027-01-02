@EndToEnd @Layer.go
Feature: Go backend: an array of the package that a statement replaces
  An array variable of a JavaScript module holds a reference: an assignment gives it another Array, and a
  reader that took the old one keeps it (ECMA-262 13.15.2). A slice of the package is such a reference, so the
  assignment is Go's own (#4016). The values are those node gives for the source, the calls made one after
  the other in one process.

  Scenario Outline: An alias shares the elements until the array is replaced and keeps the old one
    Given the JavaScript module
      """
      let N = [1, 2];
      export function alias() { const A = N; A[0] = 9; return N[0]; }
      export function swap() { const A = N; N = [7]; return A[0] * 10 + N.length; }
      """
    When it is translated to Go for "<profile>"
    Then the package contains "= []int32{1, 2}"
    And the package contains "n = []int32{7}"
    And the calls give in this order
      | call  | value |
      | alias | 9     |
      | swap  | 91    |
      | swap  | 71    |

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: An array replaced while the module loads has the length of the new one
    Given the JavaScript module
      """
      let N = [1];
      N = [2, 3];
      export function size() { return N.length; }
      export function last() { return N[1]; }
      """
    When it is translated to Go for "go1.27"
    Then the calls give in this order
      | call | value |
      | size | 2     |
      | last | 3     |

  Scenario: An empty array and one of a length only the call knows
    Given the JavaScript module
      """
      let N = [1, 2];
      let B = new Uint8Array(4);
      export function clear() { N = []; return N.length; }
      export function size() { return B.length * 10 + N.length; }
      export function fill(n) { B = new Uint8Array(n); for (let i = 0; i < B.length; i++) B[i] = i * 3; let s = 0; for (let i = 0; i < B.length; i++) s += B[i]; return s; }
      """
    When it is translated to Go for "go1.27"
    Then the calls give in this order
      | call   | value |
      | size   | 42    |
      | clear  | 0     |
      | fill 7 | 63    |
      | size   | 70    |
      | fill 0 | 0     |
      | size   | 0     |

  Scenario: No length is kept across a call, a closure or a pass of a loop that replaces the array
    Given the JavaScript module
      """
      let N = [1, 2];
      let L = [1, 2, 3, 4];
      let W = [1, 2, 3, 4];
      let C = [1, 2, 3, 4];
      let F = [1, 2, 3, 4];
      function same(a) { return a.length === 2 ? 1 : 0; }
      export function passed() { const x = same(N); N = [1, 2, 3]; return x * 10 + same(N); }
      function shrink() { L = [40, 50]; }
      export function called() { const n = L.length; shrink(); let s = 0; for (let i = 0; i < L.length; i++) s = (s + L[i]) | 0; return s * 10 + n; }
      export function looped() { let s = 0; for (let i = 0; i < W.length; i++) { s = (s + W[i]) | 0; if (i === 1) W = [10, 20, 30]; } return s; }
      export function closed(k) { const outer = () => { const inner = () => { C = [k | 0]; }; inner(); }; outer(); return C.length * 100 + C[0]; }
      export function tested(k) { if (k < F.length) { F = [1, 2, 3, 4, 5, 6]; return F[k]; } return -1; }
      """
    When it is translated to Go for "go1.27"
    Then the calls give in this order
      | call     | value |
      | passed   | 10    |
      | called   | 904   |
      | looped   | 33    |
      | closed 5 | 105   |
      | tested 4 | -1    |
      | tested 3 | 4     |
      | tested 4 | 5     |

  Scenario: What was read in front of a replacement in the same expression is the old array
    Given the JavaScript module
      """
      let V = [1, 2];
      let H = new Uint8Array([1, 2, 3, 4]);
      function renew() { V = [8]; return 1; }
      function first(a, n) { return a[0] * 100 + a.length * 10 + n; }
      export function argument() { return first(V, renew()) + V.length; }
      export function stored() { V[0] = renew() + 4; return V[0]; }
      export function between(o) { const a = H[o]; const b = (H = new Uint8Array([9, 9, 9]), H[o]); return a * 100 + b; }
      """
    When it is translated to Go for "go1.27"
    Then the calls give in this order
      | call      | value |
      | argument  | 122   |
      | stored    | 8     |
      | between 1 | 209   |

  Scenario: A replacement inside an expression gives the new array
    Given the JavaScript module
      """
      let N = [1, 2, 3];
      function swap(k) { N = [k | 0, (k | 0) + 1, 7]; return 1; }
      export function inside() { return N[0] + (N = [5, 6, 8])[1]; }
      export function index(k) { return N[swap(k | 0)] * 100 + N[0]; }
      export function compound(k) { N[1] += swap(k | 0); return N[1]; }
      export function choice(k) { return (k > 1 ? (N = [2, 2, 2]) : N)[0] * 10 + N.length; }
      """
    When it is translated to Go for "go1.27"
    Then the calls give in this order
      | call       | value |
      | inside     | 7     |
      | index 3    | 603   |
      | compound 5 | 6     |
      | choice 0   | 53    |
      | choice 2   | 23    |
      | inside     | 8     |

  Scenario: Two array variables may hold one array
    Given the JavaScript module
      """
      let P = [1, 2, 3];
      let Q = [9, 8];
      export function shared() { P = Q; P[0] = 77; return Q[0] * 10 + P.length; }
      export function parted() { P = [5]; P[0] = 6; return Q[0] * 10 + P.length; }
      """
    When it is translated to Go for "go1.27"
    Then the calls give in this order
      | call   | value |
      | shared | 772   |
      | parted | 771   |

  Scenario: An array only written by element keeps its form
    Given the JavaScript module
      """
      let N = [1, 2];
      export function f(k) { N[0] = k | 0; return N[0] + N[1]; }
      """
    When it is translated to Go for "go1.27"
    Then the package contains "= []int32{1, 2}"
    And the calls give in this order
      | call | value |
      | f 5  | 7     |
      | f -3 | -1    |
