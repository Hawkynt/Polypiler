@EndToEnd @Layer.jvm
Feature: Whole-number arithmetic on the JVM
  O0030 on the JVM (#3018, #3198, #3460): the arithmetic of JavaScript numbers that only ever hold whole numbers runs on integers;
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
