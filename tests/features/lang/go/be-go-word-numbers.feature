@EndToEnd @Layer.go
Feature: Go backend: numbers that are words
  The part of O0030 for numbers of JavaScript nothing but words is read of, or nothing but words written to (#3605): they
  are 32-bit integers in Go, in arrays and lists and through the calls of the module as well.

  Scenario: The numbers of an array two functions share are words
    Given the JavaScript source "export function mix(r, k) { r[0] = (r[0] ^ k ^ (r[2] & r[3])) | 0; r[1] = (r[1] ^ (r[0] << 3)) >>> 0; } export function f(n) { const r = [n | 0, n >>> 16, 3000000000, -7]; for (let i = 0; i < 4; i++) mix(r, i); return r[0] ^ (r[1] << 8) ^ r[2]; }"
    When it is translated to Go
    Then the package contains "func mixWords(r []uint32, k int32) {"
    And the package contains "func Mix(r []float64, k int32) {"
    And the package contains "r := []uint32{"
    And "f" of 0 is -1294971392 and of 1 is -1294971391
    And "f" of -70000 is 1305566864 and of 2147483647 is -850374913

  Scenario: An array one element of which is read as a fraction stays an array of floats
    Given the JavaScript source "export function mix(r, k) { r[0] = (r[0] ^ k ^ (r[2] & r[3])) | 0; r[1] = r[0] / 2; } export function g(n) { const r = [n | 0, 0, 3000000000, -7]; for (let i = 0; i < 3; i++) mix(r, i); return (r[1] * 10) | 0; }"
    When it is translated to Go
    Then the package contains "r := []float64{"
    And the package does not contain "mixWords"
    And "g" of 0 is 2115098127 and of 1 is 2115098122
    And "g" of -70000 is -2115407137 and of 2147483647 is 32385516

  Scenario: A fraction only words are read of is converted once
    Given the JavaScript source "export function h(n) { const m = n | 0; let s = m * 4294967296.5; let t = 0; for (let i = 0; i < 3; i++) t = (t + (s ^ i) + (s >>> 4)) | 0; return t; }"
    When it is translated to Go
    Then the package contains "s := uint32(plyToInt32(float64(m) * 4294967296.5))"
    And the package contains "int32(s>>4)"
    And "h" of 5 is 5 and of -1 is 3
    And "h" of -70000 is 805194807 and of 2147483647 is -872415229

  Scenario: The numbers of a list that grows are words
    Given the JavaScript source "export function p(n) { const m = n | 0; const w = []; for (let i = 0; i < 6; i++) w.push(i % 2 === 0 ? (m * i) | 0 : (m ^ i) >>> 0); let t = 0; for (let i = 0; i < 6; i++) t = ((t ^ (w[i] >>> 3)) + (w[i] & 255)) | 0; return t; }"
    When it is translated to Go
    Then the package contains "w := make([]uint32, 0, 6)"
    And the package does not contain "float64"
    And "p" of 5 is 43 and of -1 is -1610612487
    And "p" of -70000 is 536810151 and of 2147483647 is 1342177529

  Scenario: The conversion to a word is inlined, and right outside the integers of 64 bits
    Given the JavaScript source "export function w(n) { const i = n | 0; const v = [0.25, -1.5, 2147483648, -2147483649, 9223372036854774784, 9223372036854775808, -9223372036854775808, -9223372036854777856, 27670116110564331520, 1e300, Infinity, -Infinity, NaN]; return (v[i] | 0) + (v[i] === 0.25 ? 7 : 0); }"
    When it is translated to Go
    Then the go compiler inlines the calls of "plyToInt32"
    And "w" of 0 is 7 and of 1 is -1
    And "w" of 7 is -2048 and of 8 is 4096
    And "w" of 11 is 0 and of 12 is 0

  Scenario: The conversion of the numbers Go leaves open stays a call
    Given the JavaScript source "export function w(x) { return (x * 0.5) | 0; }"
    When it is translated to Go
    Then the go compiler does not inline the calls of "plyToInt32Far"
