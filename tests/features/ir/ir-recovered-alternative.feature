@Layer.core
Feature: A recovered operation keeps the code it replaced
  A rule of the optimizer that recovers an operation keeps the expression or the statements it replaced as
  the original part of an alternative (ADR 0400, #2194). The optimizer records the original where it
  commits the rule's replacement, so no rule can drop it. The verifier checks both parts, the interpreter
  runs the chosen part and, with CheckAlternatives, the original as well, and no backend writes an
  alternative: legalization selects a part of each, and a backend's check refuses one that is left.

  Scenario: A rotate keeps the shifts it replaced
    Given F is the C# method "public static uint F(uint x) => (x << 8) | (x >> 24);"
    When it is imported and optimized with "--opt default"
    Then the IR text of F holds "alternative(RotateLeft<u32>(x, 8:i32), ((x ShiftLeft 8:i32) Or (x ShiftRight 24:i32)))"
    And the interpreter with CheckAlternatives returns 0x34567812 for F(0x12345678)

  Scenario: A Kernighan popcount loop keeps the loop it replaced
    Given F is the C# method "public static int F(uint x) { int c = 0; while (x != 0) { x &= x - 1; c++; } return c; }"
    When it is imported and optimized with "--opt default"
    Then F holds one statement alternative whose original block contains the while loop
    And the interpreter with CheckAlternatives returns 32 for F(0xFFFFFFFF)
    And the interpreter with CheckAlternatives returns 0 for F(0)

  Scenario: A backend refuses a leftover alternative
    Given F is the C# method "public static uint F(uint x) => (x << 8) | (x >> 24);"
    When it is imported and optimized with "--opt default"
    Then the C# backend's check without legalization reports PLY0102 naming "alternative" in F

  Scenario: Parts of different types are refused
    Given a function F that returns an alternative of a u32 part and an i32 part
    Then the verifier reports PLY0100 "alternative types differ"
