@Layer.core
Feature: Relational bounds

  The relational analysis (#349) knows difference constraints x - y <= c between integer variables that
  hold at a point: from the guards on the way to it and from definitions by a constant offset that cannot
  wrap. The sources are C# methods imported into the IR; a comparison is decided where a variable is
  assigned it.

  Scenario: A loop guard proves the index below a symbolic length
    Given the analysed C# method "public static bool F(uint len) { bool c = false; uint i = 0u; while (i < len) { c = i < len; i = i + 1u; } return c; }"
    When Decide is called for the comparison assigned to "c"
    Then the answer is True

  Scenario: Constraints chain through a second guard
    Given the analysed C# method "public static bool F(uint count, uint cap, uint i) { if (count <= cap) { if (i < count) { bool c = i < cap; return c; } } return false; }"
    When Decide is called for the comparison assigned to "c"
    Then the answer is True

  Scenario: An offset index needs its own proof
    Given the analysed C# method "public static bool F(uint i, uint len) { if (i < len) { uint j = i + 1u; bool c = j < len; return c; } return false; }"
    When Decide is called for the comparison assigned to "c"
    Then the answer is Unknown
    And MaxDifference("j", "len") in the unsigned view where "c" is assigned is 0

  Scenario: A possibly wrapping addition yields no relation
    Given the analysed C# method "public static uint F(uint i) { uint j = i + 1u; return j; }"
    When MaxDifference("j", "i") is asked in the unsigned view before the return
    Then the answer is Unknown

  Scenario: A relation is not used where its guard does not dominate
    Given the analysed C# method "public static bool F(uint i, uint len) { uint t = 0u; if (i < len) { t = 1u; } else { t = 2u; } bool c = i < len; return c; }"
    When Decide is called for the comparison assigned to "c"
    Then the answer is Unknown

  Scenario: Signed and unsigned guards are not interchangeable
    Given the analysed C# method "public static bool F(int i, int len) { if (i < len) { bool c = (uint)i < (uint)len; return c; } return false; }"
    When Decide is called for the comparison assigned to "c"
    Then the answer is Unknown
