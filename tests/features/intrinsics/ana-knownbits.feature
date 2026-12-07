@Layer.core
Feature: Known-bits analysis

  For every integer and truth variable the known-bits analysis (#89) knows which bits are 0 and which are
  1 on every execution reaching a point. The sources are C# methods over uint x and y, imported into the
  IR; facts are asked before the return.

  Scenario Outline: Transfer functions with no fact about x and y
    Given the analysed C# method "public static uint F(uint x, uint y) { uint r = <expression>; return r; }"
    When the known-bits analysis runs
    Then the known zeros of "r" are <zeros> and the known ones are <ones>

    Examples:
      | expression                    | zeros      | ones       |
      | x << 4                        | 0x0000000F | 0x00000000 |
      | x \| 0x80u                    | 0x00000000 | 0x00000080 |
      | x & 0xFF00u                   | 0xFFFF00FF | 0x00000000 |
      | x >> 28                       | 0xFFFFFFF0 | 0x00000000 |
      | (x & 0x0Fu) \| 0x30u          | 0xFFFFFFC0 | 0x00000030 |
      | (x & 0x0Fu) + 0x10u           | 0xFFFFFFE0 | 0x00000010 |
      | (x << 2) + (y << 2)           | 0x00000003 | 0x00000000 |
      | x * 12u                       | 0x00000003 | 0x00000000 |
      | (uint)(byte)x                 | 0xFFFFFF00 | 0x00000000 |

  Scenario: A byte keeps its own width
    Given the analysed C# method "public static byte F(byte x) { byte r = (byte)((x & 0x0F) | 0x80); return r; }"
    When the known-bits analysis runs
    Then the known zeros of "r" are 0x70 and the known ones are 0x80

  Scenario: A value with no information stays Unknown
    Given the analysed C# method "public static uint F(uint x, uint y) { uint r = x + y; return r; }"
    When the known-bits analysis runs
    Then the known-bits fact of "r" is unknown

  Scenario: A join keeps only what both branches agree on
    Given the analysed C# method "public static byte F(bool c) { byte r = 0x12; if (c) { r = 0x32; } return r; }"
    When the known-bits analysis runs
    Then the known zeros of "r" are 0xCD and the known ones are 0x12

  Scenario: An impossible equality is decided, a possible one is not
    Given the analysed C# method "public static uint F(uint x) { uint a = x & 12u; return a; }"
    When Decide is called for "a" == 5 and for "a" == 4
    Then the answers are False and Unknown

  Scenario: A mask test refines the bits on its true edge
    Given the analysed C# method "public static uint F(uint x) { if ((x & 3u) == 0u) { return x; } else { return x + 1u; } }"
    When the known-bits analysis runs
    Then the known zeros of "x" at the entry of the then branch are 0x00000003
    And the known-bits fact of "x" at the entry of the else branch is unknown
