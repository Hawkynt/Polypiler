@Layer.core
Feature: Demanded-bits analysis

  For every integer variable the demanded-bits analysis (#85) knows which of its bits can reach an
  observable use: the union over its users of what each user needs from it, a backward fixpoint over the
  function. A bit nobody demands may be changed without changing what the function does. The sources are
  C# methods imported into the IR; the fact of a variable is the same at every point.

  Scenario Outline: What a single user demands
    Given the analysed C# method "public static <type> F(uint x, uint y) { <body> return r; }"
    When the demanded-bits analysis runs
    Then the demanded mask of "x" is <mask>

    Examples:
      | type | body                                               | mask       |
      | byte | uint a = x + y; byte r = (byte)a;                  | 0x000000FF |
      | uint | uint r = x << 24;                                  | 0x000000FF |
      | uint | uint r = x >> 24;                                  | 0xFF000000 |
      | uint | uint r = x & 0xFF00u;                              | 0x0000FF00 |
      | uint | uint r = x \| 0xFFu;                               | 0xFFFFFF00 |
      | byte | int a = (int)x >> 24; byte r = (byte)a;            | 0xFF000000 |
      | uint | uint a = x * y; uint r = a & 0xFFFFu;              | 0x0000FFFF |
      | bool | bool r = x < y;                                    | 0xFFFFFFFF |

  Scenario: Several users are united
    Given the analysed C# method "public static uint F(uint x) { uint a = x & 0xFFu; uint b = x >> 28; uint r = a | b; return r; }"
    When the demanded-bits analysis runs
    Then the demanded mask of "x" is 0xF00000FF

  Scenario: A value nobody uses demands nothing
    Given the analysed C# method "public static uint F(uint x, uint y) { uint dead = x + 1u; uint r = y + 2u; return r; }"
    When the demanded-bits analysis runs
    Then the demanded mask of "dead" is 0x00000000
    And the demanded mask of "x" is 0x00000000

  Scenario: An observable use demands every bit
    Given the analysed C# method "public static byte F(uint x, uint[] p) { uint a = x + 1u; p[0] = a; byte r = (byte)a; return r; }"
    When the demanded-bits analysis runs
    Then the demanded mask of "a" is 0xFFFFFFFF

  Scenario: Flipping bits that are not demanded cannot change the result
    Given the analysed C# method "public static byte F(uint x, uint y) { uint a = x + y; byte r = (byte)a; return r; }"
    When the demanded-bits analysis runs
    Then the demanded mask of "x" is 0x000000FF
    When it is executed with y = 1 and every x whose low byte is 0x7F and whose other bytes are each 0x00, 0x01, 0x5A, 0x80 or 0xFF
    Then the result is 0x80 in every execution
