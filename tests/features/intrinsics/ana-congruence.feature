@Layer.core
Feature: Congruence analysis

  For every integer variable the congruence analysis (#84) knows a modulus and a residue: the value, read
  as unsigned, satisfies v ≡ residue (mod modulus) on every execution reaching a point. The sources are C#
  methods imported into the IR; facts are asked before the return.

  Scenario Outline: Transfer functions with no fact about x
    Given the analysed C# method "public static uint F(uint x, bool c) { <body> return r; }"
    When the congruence analysis runs
    Then "r" is congruent to <residue> modulo <modulus>

    Examples:
      | body                                       | residue | modulus |
      | uint r = x * 8u;                           | 0       | 8       |
      | uint a = x * 8u; uint r = a + 2u;          | 2       | 8       |
      | uint r = x << 3;                           | 0       | 8       |
      | uint r = x * 12u;                          | 0       | 4       |
      | uint a = x & 127u; uint r = a * 12u;       | 0       | 12      |
      | uint r = 3u; if (c) { r = 7u; }            | 3       | 4       |
      | uint r = x & 0xFFFFFFF8u;                  | 0       | 8       |

  Scenario: A loop counter with step 4 is a multiple of 4
    Given the analysed C# method "public static uint F(uint len) { uint i = 0u; while (i < len) { i = i + 4u; } return i; }"
    When the congruence analysis runs
    Then "i" is congruent to 0 modulo 4

  Scenario: A multiplication that may wrap loses the odd part of its modulus
    Given the analysed C# method "public static byte F(byte x) { byte r = (byte)(x * 6); return r; }"
    When the congruence analysis runs
    Then "r" is congruent to 0 modulo 2

  Scenario: A value with no information stays Unknown
    Given the analysed C# method "public static uint F(uint x, uint y) { uint r = x + y; return r; }"
    When the congruence analysis runs
    Then the congruence fact of "r" is Unknown

  Scenario: A residue test is decided
    Given the analysed C# method "public static uint F(uint x) { uint a = x * 8u; uint b = a + 2u; return b; }"
    When Decide is called for "b" == 5 and for "b" == 10
    Then the answers are False and Unknown

  Scenario: Remainder by a divisor of the modulus is a constant
    Given the analysed C# method "public static uint F(uint x) { uint a = x * 8u; uint b = a + 6u; uint r = b % 4u; return r; }"
    When the congruence analysis runs
    Then "r" is the constant 2
