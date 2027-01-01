@Layer.core
Feature: Interleave and deinterleave

  # The IR is a typed tree (ADR 0009) without tuples: Deinterleave gives one value of its operand type,
  # the even groups - the projection Even, %a below - in the lower half and the odd ones - Odd, %b - in
  # the upper half. The group size g is a constant attribute after the operands. The IR has no integers
  # of 128 bits, so the widest interleave takes two u32 halves.

  Scenario Outline: Interleaving two halves
    Given the IR "%r = <op> %a, %b"
    When it is interpreted with a = <a> and b = <b>
    Then %r is <result>

    Examples:
      | op                    | a      | b      | result     |
      | Interleave.u8[g=1]    | 0xFF   | 0x00   | 0x5555     |
      | Interleave.u8[g=1]    | 0x00   | 0xFF   | 0xAAAA     |
      | Interleave.u8[g=1]    | 0x0F   | 0x33   | 0x0A5F     |
      | PairwiseInterleave.u8 | 0x12   | 0x34   | 0x0D42     |
      | Interleave.u16[g=8]   | 0x1234 | 0xABCD | 0xAB12CD34 |

  Scenario Outline: Deinterleaving returns the even groups first
    Given the IR "%a, %b = <op> %x"
    When it is interpreted with x = <x>
    Then %a is <a> and %b is <b>

    Examples:
      | op                       | x          | a      | b      |
      | Deinterleave.u16[g=1]    | 0x0F5A     | 0x3C   | 0x33   |
      | Deinterleave.u16[g=1]    | 0x0A5F     | 0x0F   | 0x33   |
      | PairwiseDeinterleave.u16 | 0x1E4C     | 0x60   | 0x37   |
      | Deinterleave.u32[g=8]    | 0xAB12CD34 | 0x1234 | 0xABCD |

  Scenario: The fallback lowers to parallel deposit with constant masks
    Given the IR "%r = Interleave.u8[g=1] %a, %b"
    When ExpandIntrinsics runs for the family "Interleave" only
    Then the IR contains ParallelBitDeposit.u16 with mask 0x5555 and ParallelBitDeposit.u16 with mask 0xAAAA
    And interpreting both versions for all 65536 pairs of a and b gives 0 mismatches

  Scenario: A group size that does not divide the width is refused
    Given the IR "%r = Interleave.u8[g=16] %a, %b"
    When the verifier runs
    Then it reports PLY0255 for attribute 'g' = 16

  Scenario: Signed operands are refused
    Given the IR "%r = Interleave.i8[g=1] %a, %b"
    When the verifier runs
    Then it reports PLY0252 "intrinsic 'Interleave' does not admit i8 as operand 0"
