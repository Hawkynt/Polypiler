@Layer.core
Feature: Shift and mask primitive
  Output bits that keep their position are one masked value; output bits that read an input bit a fixed
  distance below or above are one masked logical shift. The candidates are those of BitPerm's blocks shl
  and shr, and the mask is the delta 0 of its solver.

  Scenario: A group moved up by four is one masked shift
    Given the mapping "8:[?,?,?,?,0,1,2,3]" with all source entries remaining and the cost table "bitperm-modern"
    When the shift primitive proposes candidates
    Then there is exactly one candidate: "left 4" with Routed 0xF0 and cost 2
    And its term "ShiftLeft(And(v0, 0x0F), 4)" evaluates 0xB4 to 0x40

  Scenario: A reversal decomposes into eight single-bit shifts
    Given the mapping "8:[7,6,5,4,3,2,1,0]"
    When the shift primitive proposes candidates
    Then the left candidates are amounts 1, 3, 5, 7 with Routed 0x10, 0x20, 0x40, 0x80
    And the right candidates are amounts 1, 3, 5, 7 with Routed 0x08, 0x04, 0x02, 0x01

  Scenario: Bits that stay in place are a mask
    Given the mapping "8:[0,1,2,3,?,?,?,?]"
    When the shift primitive proposes candidates
    Then the only candidate is "mask" with Routed 0x0F, cost 1 and term "And(v0, 0x0F)"

  Scenario: A wrap-around route is not offered as one shift
    Given the mapping "8:[7,0,1,2,3,4,5,6]"
    When the shift primitive proposes candidates
    Then no candidate has Routed 0xFF
    And the candidates are "left 1" with Routed 0xFE and "right 7" with Routed 0x01

  @EndToEnd
  Scenario: The shift candidates of BitPerm's test mappings are those of its own blocks
    Given the pinned BitPerm page imported from the corpus
    When its shl and shr findRoutings run under node on the 19 test route maps of "tests/fixtures/permutation/bitperm-routemaps.json"
    Then they agree with "tests/fixtures/permutation/prim-shift/bitperm-routings.json"
    And the shift primitive offers exactly those left and right candidates for the same 19 mappings
