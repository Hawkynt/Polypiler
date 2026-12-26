@EndToEnd @Layer.go
Feature: Go backend: functions that are one operator
  JavaScript computes on 32 bits through functions such as Add32 and Xor32; Go has the operators, and
  the package writes them where the functions are called (#3282).

  Scenario: Functions of one operator are operators
    Given the JavaScript source "function Add32(a, b) { return (a + b) >>> 0; } function Xor32(a, b) { return (a ^ b) >>> 0; } export function f(n) { const a = (n | 0) >>> 0; return Xor32(Add32(a, 5), a) | 0; }"
    When it is translated to Go
    Then the package does not contain "add32("
    And the package does not contain "xor32("
    And "f" of 0 is 5 and of -1 is -5

  Scenario: A function of several operators stays a function
    Given the JavaScript source "function Mix(a, b) { return ((a ^ b) + a) >>> 0; } export function g(n) { const a = (n | 0) >>> 0; return (Mix(a, 1) ^ Mix(3, a)) | 0; }"
    When it is translated to Go
    Then the package contains "mix("
    And "g" of 0 is 7 and of 4 is 3

  Scenario: The operands keep their order
    Given the JavaScript source "function Sub32(a, b) { return (a - b) >>> 0; } let k = 0; function next() { k = (k + 1) | 0; return k; } export function h(n) { k = n | 0; return Sub32(k, next()) | 0; }"
    When it is translated to Go
    Then the package does not contain "sub32("
    And "h" of 0 is -1 and of 7 is -1
