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

  Scenario: An arithmetic shift stays on int32
    Given the JavaScript source "function half(a) { return (a >> 1) >>> 0; } export function g(n) { return half(n | 0) % 1000; }"
    When it is translated to Go
    Then the package contains "uint32(n>>1)"
    And "g" of 5 is 2 and of -2 is 295
