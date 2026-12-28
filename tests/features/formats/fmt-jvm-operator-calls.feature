@EndToEnd @Layer.jvm
Feature: Functions that are one operator on the JVM
  JavaScript computes on 32 bits through functions such as Add32 and Xor32. The JVM has the instructions, and the
  translation writes them where the functions are called.

  Scenario: Functions of one operator are instructions
    Given the JavaScript module "function Add32(a, b) { return (a + b) >>> 0; } function Xor32(a, b) { return (a ^ b) >>> 0; } export function f(n) { const a = (n | 0) >>> 0; return Xor32(Add32(a, 5), a) | 0; }"
    When it is translated to JVM bytecode
    Then "f" does not call "Add32"
    And "f" does not call "Xor32"
    And java prints -5 for "f" of -1

  Scenario: A function of several operators stays a function
    Given the JavaScript module "function Mix(a, b) { return ((a ^ b) + a) >>> 0; } export function f(n) { const a = (n | 0) >>> 0; return (Mix(a, 1) ^ Mix(3, a)) | 0; }"
    When it is translated to JVM bytecode
    Then "f" calls "Mix"
    And java prints 3 for "f" of 4

  Scenario: The operands keep their order
    Given the JavaScript module "function Sub32(a, b) { return (a - b) >>> 0; } let k = 0; function next() { k = (k + 1) | 0; return k; } export function f(n) { k = n | 0; return Sub32(k, next()) | 0; }"
    When it is translated to JVM bytecode
    Then "f" does not call "Sub32"
    And java prints -1 for "f" of 7
