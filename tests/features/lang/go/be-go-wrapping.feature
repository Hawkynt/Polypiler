@EndToEnd @Layer.go
Feature: Go backend: bit operations on the type they end in
  JavaScript computes bitwise operators on int32 and wraps at the end; the Go computes on the type the
  value ends in (#3106), and only what depends on the sign stays on int32.

  Scenario: Packing four bytes needs no conversion to int32
    Given the JavaScript source "function pack(a, b, c, d) { return (((d & 255) << 24) | ((c & 255) << 16) | ((b & 255) << 8) | (a & 255)) >>> 0; } export function f(n) { return pack((n | 0) >>> 0, 2, 3, 0x84) % 65536; }"
    When it is translated to Go
    Then the package does not contain "uint32(int32("
    And "f" of 1 is 513 and of -1 is 767

  Scenario: Four bytes in a row are read as one word
    Given the JavaScript source "function pack(a, b, c, d) { return (((d & 255) << 24) | ((c & 255) << 16) | ((b & 255) << 8) | (a & 255)) >>> 0; } export function w(i) { const b = new Uint8Array([1, 2, 3, 4, 5, 6]); const k = i | 0; return pack(b[k], b[k + 1], b[k + 2], b[k + 3]) % 65537; }"
    When it is translated to Go
    Then the package contains "binary.LittleEndian.Uint32(b[k:])"
    And "w" of 0 is 65023 and of 2 is 65023

  Scenario: Bytes that are not in a row are read one by one
    Given the JavaScript source "function pack(a, b, c, d) { return (((d & 255) << 24) | ((c & 255) << 16) | ((b & 255) << 8) | (a & 255)) >>> 0; } export function v(i) { const b = new Uint8Array([1, 2, 3, 4, 5, 6]); const k = i | 0; return pack(b[k], b[k + 1], b[k + 3], b[k + 2]) % 65537; }"
    When it is translated to Go
    Then the package does not contain "encoding/binary"
    And "v" of 0 is 65278 and of 2 is 65278

  Scenario: Two bytes a function joins in 32 bits are one load
    Given the JavaScript source "function little(a, b) { return ((b & 255) << 8) | (a & 255); } function big(a, b) { return ((a & 255) << 8) | (b & 255); } export function h(i) { const b = new Uint8Array([1, 2, 3, 4, 5, 254]); const k = i | 0; return little(b[k], b[k + 1]) ^ big(b[k], b[k + 1]) << 1; }"
    When it is translated to Go
    Then the package contains "int32(binary.LittleEndian.Uint16(b[k:]))"
    And the package contains "int32(binary.BigEndian.Uint16(b[k:]))"
    And "h" of 0 is 5 and of 4 is 62969

  Scenario: Two bytes a function puts 16 bits apart stay a call
    Given the JavaScript source "function pack(a, b) { return ((b & 255) << 16) | (a & 255); } export function s(i) { const b = new Uint8Array([1, 2, 3, 4, 5, 6]); const k = i | 0; return pack(b[k], b[k + 1]); }"
    When it is translated to Go
    Then the package does not contain "encoding/binary"
    And "s" of 0 is 131073 and of 4 is 393221

  Scenario: An arithmetic shift stays on int32
    Given the JavaScript source "function half(a) { return (a >> 1) >>> 0; } export function g(n) { return half(n | 0) % 1000; }"
    When it is translated to Go
    Then the package contains "uint32(n>>1)"
    And "g" of 5 is 2 and of -2 is 295

  Scenario: A word joined by one function and made unsigned by another needs no conversion
    Given the JavaScript source "function xor32(a, b) { return (a ^ b) >>> 0; } function toUint32(v) { return v >>> 0; } export function j(n) { const rk = new Uint32Array([1, 0x80000002, 3]); let s = (n | 0) >>> 0; s = toUint32(xor32(s, rk[1])); return s % 65536; }"
    When it is translated to Go
    Then the package does not contain "int32(s)"
    And "j" of 5 is 7 and of 65535 is 65533

  Scenario: An arithmetic shift made unsigned by another function stays on int32
    Given the JavaScript source "function sar32(a, n) { return (a >> n) >>> 0; } function toUint32(v) { return v >>> 0; } export function q(n) { let s = (n | 0) >>> 0; s = toUint32(sar32(s, 1)); return s % 65536; }"
    When it is translated to Go
    Then the package contains "int32(s)"
    And "q" of 5 is 2 and of 65537 is 32768
