@EndToEnd @Layer.jvm
Feature: Whole-number arithmetic on the JVM
  O0030 on the JVM (#3018, #3198, #3460, #3463, #3957, #3987): the arithmetic of JavaScript numbers that only ever hold whole numbers runs on integers;
  what shows the sign of a zero stays a double.

  Scenario: An index of whole numbers is computed with integers
    Given the JavaScript
      """
      const B = [3, 1, 4, 1, 5, 9, 2, 6, 5, 3, 5, 8, 9, 7, 9, 11];
      export function f(i) { i = i | 0; return B[i * 4 + 1]; }
      """
    When it is translated to JVM bytecode
    Then the method f has no floating-point instruction
    And java prints "1 9 3 7" for f of 0 to 3, as node does

  Scenario: A value whose negative zero is seen stays a double
    Given the JavaScript
      """
      export function f(x) { const p = (x | 0) % 17; return 1 / p; }
      """
    When it is translated to JVM bytecode
    Then the method f has floating-point instructions
    And java prints "-Infinity" for f of -17 to -17, as node does

  Scenario: A position a loop tests and steps is an integer
    Given the JavaScript
      """
      export function f(n) { const s = [3, 1, 4, 1, 5, 9]; let t = n | 0; let p = 0; while (p < s.length && t < 1000) { t = (t * 7 + (s[p] | 0)) | 0; p += 2; } return t; }
      """
    When it is translated to JVM bytecode
    Then the method f has no floating-point instruction
    And java prints "180 523" for f of 0 to 1, as node does

  Scenario: A counter of fractions stays a double
    Given the JavaScript
      """
      export function g(n) { let t = n | 0; for (let x = 0; x < 2; x += 0.5) t = (t + x * 2) | 0; return t; }
      """
    When it is translated to JVM bytecode
    Then the method g has floating-point instructions
    And java prints "6 7" for g of 0 to 1, as node does

  Scenario: A sum converted by a function is a sum of integers
    Given the JavaScript
      """
      function ToUint32(value) { return value >>> 0; }
      export function f(n) { const a = (n | 0) >>> 0; const b = (a ^ 5) >>> 0; return ToUint32(a + b) | 0; }
      """
    When it is translated to JVM bytecode
    Then the method f has no floating-point instruction
    And java prints "-7 5 5 9" for f of -1 to 2, as node does

  Scenario: A product a double rounds is still rounded
    Given the JavaScript
      """
      function ToUint32(value) { return value >>> 0; }
      export function g(n) { const a = (n | 0) >>> 0; return ToUint32(a * a) | 0; }
      """
    When it is translated to JVM bytecode
    Then the method g has floating-point instructions
    And java prints "0 0 1" for g of -1 to 1, as node does

  Scenario: A sum with an element that may be missing is a sum of integers
    Given the JavaScript
      """
      function ToUint32(value) { return value >>> 0; }
      const K = [4294967295, 7, 2654435769];
      export function f(n) { const i = n | 0; return ToUint32(i + K[i]) | 0; }
      """
    When it is translated to JVM bytecode
    Then the method f has no floating-point instruction
    And java prints "0 -1 8 -1640531525 0" for f of -1 to 3, as node does

  Scenario: A missing element whose NaN is seen stays a double
    Given the JavaScript
      """
      const K = [1, 7, 9];
      export function g(n) { const i = n | 0; const s = i + K[i]; return s === s ? 1 : 0; }
      """
    When it is translated to JVM bytecode
    Then the method g has floating-point instructions
    And java prints "0 1 1 1 0" for g of -1 to 3, as node does

  Scenario: A length handed to a helper is an integer
    Given the JavaScript
      """
      /** @param {Int32Array} a @param {number} n */
      function sum(a, n) { let t = 0; for (let i = 0; i < n; i += 2) t = (t * 31 + a[i]) | 0; return t; }
      const T = new Int32Array([3, 1, 4, 1, 5, 9, 2, 6]);
      export function f(k) { return (sum(T, T.length - 1) + k) | 0; }
      """
    When it is translated to JVM bytecode
    Then the method sum has no floating-point instruction
    And java prints "93374 93375" for f of 0 to 1, as node does

  Scenario: A helper that also gets a fraction keeps its double
    Given the JavaScript
      """
      /** @param {Int32Array} a @param {number} n */
      function sum(a, n) { let t = 0; for (let i = 0; i < n; i += 2) t = (t * 31 + a[i]) | 0; return t; }
      const T = new Int32Array([3, 1, 4, 1, 5, 9, 2, 6]);
      export function f(k) { return (sum(T, T.length - 1) + sum(T, (k | 0) / 2)) | 0; }
      """
    When it is translated to JVM bytecode
    Then the method sum has floating-point instructions
    And java prints "93374 93377" for f of 0 to 1, as node does

  Scenario: The calls inside the module of an exported function go to a copy
    Given the JavaScript
      """
      /** @param {Int32Array} a @param {number} n */
      export function sum(a, n) { let t = 0; for (let i = 0; i < n; i += 2) t = (t * 31 + a[i]) | 0; return t; }
      const T = new Int32Array([3, 1, 4, 1, 5, 9, 2, 6]);
      export function f(k) { return (sum(T, T.length - 1) + k) | 0; }
      """
    When it is translated to JVM bytecode
    Then the method sum has floating-point instructions
    And the method sum$whole has no floating-point instruction
    And java prints "93374 93375" for f of 0 to 1, as node does

  Scenario: A size in a constant field of an object is read as an integer
    Given the JavaScript
      """
      const T = new Int32Array([3, 1, 4, 1, 5, 9, 2, 6]);
      class Sized {
        constructor(kind) { this.RATE = kind === 0 ? 16 : 24; this.WORDS = this.RATE / 4; }
        sum() { let t = 0; for (let i = 0; i < this.WORDS / 2; ++i) t = (t * 31 + T[i + this.WORDS / 2]) | 0; return t; }
      }
      export function f(k) { return new Sized(k | 0).sum(); }
      """
    When it is translated to JVM bytecode
    Then the class Sized compares no doubles
    And java prints "125 1125" for f of 0 to 1, as node does

  Scenario: A field that also gets a fraction keeps its double
    Given the JavaScript
      """
      const T = new Int32Array([3, 1, 4, 1, 5, 9, 2, 6]);
      class Sized {
        constructor(kind) { this.RATE = kind === 0 ? 16 : 18; this.WORDS = this.RATE / 4; }
        sum() { let t = 0; for (let i = 0; i < this.WORDS; ++i) t = (t * 31 + T[i]) | 0; return t; }
      }
      export function f(k) { return new Sized(k | 0).sum(); }
      """
    When it is translated to JVM bytecode
    Then the class Sized compares doubles
    And java prints "90459 2804234" for f of 0 to 1, as node does

  Scenario: A method called on an object the caller made goes to a copy
    Given the JavaScript
      """
      const T = new Int32Array([3, 1, 4, 1, 5, 9, 2, 6]);
      class Finder {
        constructor(k) { this.k = k | 0; }
        /** @param {number} n */
        at(n) { let t = this.k; for (let i = 0; i < n; ++i) t = (t * 31 + T[i]) | 0; return t; }
      }
      export function f(k) { const finder = new Finder(k); return finder.at(T.length - 5); }
      """
    When it is translated to JVM bytecode
    Then the method at$whole has no floating-point instruction
    And java prints "2918 32709" for f of 0 to 1, as node does

  Scenario: A method called on an object that may be missing has no copy
    Given the JavaScript
      """
      const T = new Int32Array([3, 1, 4, 1, 5, 9, 2, 6]);
      class Finder {
        constructor(k) { this.k = k | 0; }
        /** @param {number} n */
        at(n) { let t = this.k; for (let i = 0; i < n; ++i) t = (t * 31 + T[i]) | 0; return t; }
      }
      export function f(k) {
        let finder = null;
        if ((k | 0) > 0) finder = new Finder(k);
        try { return finder.at(T.length - 5); } catch (e) { return -1; }
      }
      """
    When it is translated to JVM bytecode
    Then there is no method at$whole
    And java prints "-1 32709" for f of 0 to 1, as node does

  Scenario: The position grows by the length of a match
    Given the JavaScript
      """
      const T = new Int32Array([3, 3, 3, 1, 5, 5, 2, 6]);
      class Match { /** @param {number} length */ constructor(length) { this.length = length; } }
      class Finder {
        constructor(k) { this.k = k | 0; }
        /** @param {number} p */
        find(p) { let length = 1; while (p + length < T.length && T[p + length] === T[p]) ++length; return new Match(length); }
      }
      export function f(k) {
        const finder = new Finder(k); let t = finder.k;
        for (let p = 0; p < T.length;) { const m = finder.find(p); t = (t * 31 + T[p]) | 0; p += m.length; }
        return t;
      }
      """
    When it is translated to JVM bytecode
    Then the method find$whole computes with no double
    And java prints "2805227 31434378" for f of 0 to 1, as node does

  Scenario: Java code gives the finder a fraction
    Given the JavaScript
      """
      const T = new Int32Array([3, 3, 3, 1, 5, 5, 2, 6]);
      class Match { /** @param {number} length */ constructor(length) { this.length = length; } }
      class Finder {
        constructor(k) { this.k = k | 0; }
        /** @param {number} p */
        find(p) { return p > 100 ? new Match(p - 100) : new Match(T[p] > 3 ? 2 : 1); }
      }
      export function f(k) {
        const finder = new Finder(k); let t = finder.k;
        for (let p = 0; p < T.length;) { const m = finder.find(p); t = (t * 31 + T[p]) | 0; p += m.length; }
        return t;
      }
      """
    When it is translated to JVM bytecode
    Then the method f computes with no double
    And java prints "-1543763573 199046762" for f of 0 to 1, as node does
    And java finds a length of 1.5 at 101.5, as node does

  Scenario: An object that is kept may be written by others
    Given the JavaScript
      """
      const T = new Int32Array([3, 3, 3, 1, 5, 5, 2, 6]);
      class Match { /** @param {number} length */ constructor(length) { this.length = length; } }
      class Finder {
        constructor(k) { this.k = k | 0; this.last = new Match(1); }
        /** @param {number} p */
        find(p) { let length = 1; while (p + length < T.length && T[p + length] === T[p]) ++length; this.last = new Match(length); return this.last; }
      }
      export function f(k) {
        const finder = new Finder(k); let t = finder.k;
        for (let p = 0; p < T.length;) { const m = finder.find(p); t = (t * 31 + T[p]) | 0; p += m.length; }
        return t;
      }
      """
    When it is translated to JVM bytecode
    Then there is no method find$whole
    And java prints "2805227 31434378" for f of 0 to 1, as node does
